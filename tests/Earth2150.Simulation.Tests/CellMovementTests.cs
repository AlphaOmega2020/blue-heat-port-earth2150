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
        // a straight step; a diagonal start takes 11/8 of it, a stop never more. A segment lasts whole ticks, rounded down.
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

        Assert.Equal(1 + 16 + 12, ticks); // 12 × 11 / 8 = 16.5 ticks, rounded down to 16 when the segment starts (0x4AA3CB), the stop 12
        Assert.Equal(FixVec2.CellCenter(21, 21), diagonal.Position);
    }

    [Fact]
    public void A_unit_at_rest_turns_on_the_spot_three_eighths_of_a_straight_step_per_45_degrees_rounded_down()
    {
        // 45° take 3/8 of a straight step rounded down to whole ticks (⌊4.5⌋ = 4 of 12, as the original fixes a segment's ticks) before
        // the start: the unit reserves the cell and stages the turn on the tick of the order; the turn counts from the next and ends on
        // the fourth, where the start is staged and counts from the next again. The diagonal start (⌊16.5⌋ = 16 ticks) and the stop (12)
        // end on tick 32 after the order's, as the original's 4 + 16 + 12.
        var world = World();
        var tank = Spawn(world, 20, 20); // facing east
        world.Issue(new MoveCommand(1, [tank.Id], 21, 21));
        world.Step();
        Assert.True(tank.StepActive); // the cell is held while it turns
        Assert.Equal(new[] { (20, 20), (21, 21) }, Held(tank));
        Assert.Equal(FixVec2.CellCenter(20, 20), tank.Position);
        Assert.Equal(0, tank.Heading); // the turn counts from the next tick
        world.Step();
        Assert.Equal(2048, tank.Heading); // a quarter of the 45° in each of its 4 ticks
        Assert.Equal(4 + 16 + 12 - 1, RunWhileMoving(world, 100));

        // A reversal (180°) is four turns of 4 ticks, then the start (12) and the stop (12) after the staging tick.
        var back = Spawn(world, 5, 5);
        world.Issue(new MoveCommand(1, [back.Id], 4, 5));
        Assert.Equal(1 + 4 * 4 + 12 + 12, RunWhileMoving(world, 100));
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

        // The start and the crossing before the bend, the arc, the crossing after it and the stop (12 ticks a straight step); every
        // segment lasts whole ticks, rounded down: a diagonal 12 × 11 / 8 = 16.5 → 16, the arcs 12 × 10 / 8 = 15 and 12 × 15 / 8 = 22.5 → 22.
        var before = inX != 0 && inY != 0 ? 16 : 12;
        var after = outX != 0 && outY != 0 ? 16 : 12;
        var arc = 12 * arcEighths / 8;
        Assert.Equal(FixVec2.CellCenter(goal.X, goal.Y), tank.Position);
        Assert.InRange(turning, arc - 2, arc + 1);
        Assert.Equal(1 + 2 * before + arc + after + 12, 1 + ticks);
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
        for (var i = 0; !(tank.StepActive && tank.StepTo == (18, 15)); i++)
        {
            Assert.True(i < 200, $"the unit never stepped to (18, 15): at {tank.Position.Cell}");
            world.Step();
        }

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
    public void A_world_saved_while_a_pushed_unit_turns_on_its_centre_goes_on_exactly()
    {
        // The corridor of the push test: the enemy at (7, 5) facing east is pushed into the niche at (7, 4), 90° off, so it turns on
        // its centre in two segments before its start. Saved there, the push mark (the step's 10th field) has to come back: without
        // it the restored start would need a way through its cell, find none, and be given up at the next look.
        NavGrid Corridor()
        {
            var nav = new NavGrid(40, 40, NavGrid.Blocked);
            for (var x = 0; x < 40; x++)
                nav.SetTerrainCost(x, 5, NavGrid.Normal);
            nav.SetTerrainCost(7, 4, NavGrid.Normal);
            return nav;
        }

        var a = new SimWorld(Corridor(), seed: 9) { StatsResolver = _ => Tank };
        var mover = Spawn(a, 5, 5);
        var enemy = a.SpawnUnit("TANK", 2, FixVec2.CellCenter(7, 5), stats: Tank);
        a.Issue(new MoveCommand(1, [mover.Id], 12, 5));
        WorldSnapshot? saved = null;
        for (var i = 0; i < 400 && saved == null; i++)
        {
            a.Step();
            var snapshot = a.CaptureSnapshot();
            if (snapshot.Entities.Single(e => e.Owner == 2).Activity is { Step: { } step, Turn: not null } && step.EndsWith(",1"))
                saved = snapshot;
        }

        Assert.NotNull(saved);
        Assert.Equal("Start", KindOf(enemy));
        Assert.Equal(FixVec2.CellCenter(7, 5), enemy.Position); // still turning on its centre
        Assert.Equal((7, 4), enemy.StepTo);

        var b = new SimWorld(Corridor(), seed: 9) { StatsResolver = _ => Tank };
        Spawn(b, 5, 5);
        b.SpawnUnit("TANK", 2, FixVec2.CellCenter(7, 5), stats: Tank);
        b.ApplySnapshot(JsonSerializer.Deserialize<WorldSnapshot>(JsonSerializer.Serialize(saved))!);
        Assert.Equal(a.StateHash(), b.StateHash());
        var ticks = 0;
        do
        {
            a.Step();
            b.Step();
            ticks++;
            Assert.Equal(a.StateHash(), b.StateHash());
        }
        while (ticks < 600 && (a.Units.Any(u => u.IsMoving || u.StepActive) || b.Units.Any(u => u.IsMoving || u.StepActive)));

        Assert.True(ticks > 8, $"only {ticks} ticks");
        Assert.Equal((7, 4), enemy.Position.Cell);
        Assert.Equal((12, 5), mover.Position.Cell);
        Assert.Equal(new[] { (7, 4), (12, 5) }, b.Units.OrderBy(u => u.Owner == 2 ? 0 : 1).Select(u => u.Position.Cell));
    }

    [Theory]
    [InlineData(0)] // stop
    [InlineData(1)] // hold position
    [InlineData(2)] // a new way the other way
    public void An_order_during_a_pushed_units_turn_does_not_give_the_push_up(int order)
    {
        // The corridor push: the enemy at (7, 5) is pushed into the niche at (7, 4) and turns on its centre first. A stop, a hold or a
        // new way given to it meanwhile keeps the push (another unit's demand for the cell): it goes into the niche, holding no other
        // cell, and a new way goes on from there once the mover has passed.
        var nav = new NavGrid(40, 40, NavGrid.Blocked);
        for (var x = 0; x < 40; x++)
            nav.SetTerrainCost(x, 5, NavGrid.Normal);
        nav.SetTerrainCost(7, 4, NavGrid.Normal);
        var world = new SimWorld(nav, seed: 9) { StatsResolver = _ => Tank };
        var mover = Spawn(world, 5, 5);
        var enemy = world.SpawnUnit("TANK", 2, FixVec2.CellCenter(7, 5), stats: Tank);
        world.Issue(new MoveCommand(1, [mover.Id], 12, 5));
        for (var i = 0; i < 400 && !(KindOf(enemy) == "Start" && enemy.Position == FixVec2.CellCenter(7, 5)); i++)
            world.Step();
        Assert.Equal("Start", KindOf(enemy)); // pushed, still turning on its centre
        Assert.Equal((7, 4), enemy.StepTo);

        world.Issue(order switch
        {
            0 => new StopCommand(2, [enemy.Id]),
            1 => new HoldPositionCommand(2, [enemy.Id]),
            _ => (Command)new MoveCommand(2, [enemy.Id], 2, 5),
        });
        var inNiche = false;
        for (var i = 0; i < 600 && (world.Units.Any(u => u.IsMoving || u.StepActive) || !inNiche); i++)
        {
            world.Step();
            Assert.All(Held(enemy), c => Assert.Contains(c, new[] { (7, 5), (7, 4), (6, 5), (5, 5), (4, 5), (3, 5), (2, 5), (8, 5) }));
            inNiche |= enemy.Position.Cell == (7, 4);
        }

        Assert.True(inNiche, "the pushed unit went into the niche");
        Assert.Equal((12, 5), mover.Position.Cell);
        Assert.False(enemy.StepActive);
        Assert.Equal(order == 2 ? (2, 5) : (7, 4), enemy.Position.Cell);
        Assert.Equal(new[] { enemy.Position.Cell }, Held(enemy));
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
        // every 45° it turns, here at the end of the segment under way) and plans its way again.
        var world = World();
        var unit = Spawn(world, 10, 10);
        world.Issue(new MoveCommand(1, [unit.Id], 14, 14));
        world.Step();
        Assert.Equal((11, 11), unit.CurrentPath[0]);
        Assert.NotEqual(8192, unit.Heading); // still turning towards it
        world.SpawnStructure("WALL", 2, (11, 10), 0, new UnitStats { MaxHp = 100, Structure = new StructureStats() }, [(11, 10)]);
        RunWhileMoving(world, 20 * SimWorld.TicksPerSecond, () =>
            Assert.False(unit.StepActive && unit.StepFrom == (10, 10) && unit.StepTo == (11, 11) && unit.Position != FixVec2.CellCenter(10, 10),
                $"tick {world.Tick}: stepped past the closed corner"));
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

    /// <summary>The segment a unit is on (Start, Cross, Stop, Plain), or "none" at rest; the property is internal.</summary>
    private static string KindOf(Unit unit) =>
        !unit.StepActive ? "none" : typeof(Unit).GetProperty("StepKind", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)?.GetValue(unit)?.ToString() ?? "?";

    [Fact]
    public void A_pushed_ship_whose_guns_do_not_bear_is_not_held_on_its_cells_by_the_turn_of_its_hull()
    {
        // A water corridor along y = 5 with a niche at (7, 4). The ship at (7, 5) lies facing an enemy to the west, which its bow gun
        // (±45°) covers. Pushed into the niche it has to turn north first; the turn that brings the gun to bear on the enemy is not
        // allowed to drag the hull back meanwhile (it held the ship and the pusher on their cells for good).
        var nav = new NavGrid(40, 40, NavGrid.Blocked);
        foreach (var (x, y) in Enumerable.Range(0, 40).Select(x => (x, 5)).Append((7, 4)))
            nav.SetWater(x, y, true);
        var bowGun = new WeaponStats { Id = "BOWGUN", Range = Fix.FromInt(6), Damage = 1, ShootDelay = 10, YawHalfRange = 8192 };
        var ship = new UnitStats
        {
            MaxHp = 100000, Speed = Fix.FromRatio(20, 12), MoveDelay = 12, TurnRate = 65536, Movement = MovementClass.Naval, SightRadius = 30, Weapons = [bowGun],
        };
        var unarmed = new UnitStats { MaxHp = 100, Speed = Fix.FromRatio(20, 12), MoveDelay = 12, TurnRate = 65536, Movement = MovementClass.Naval, SightRadius = 30 };
        var world = new SimWorld(nav, seed: 9) { StatsResolver = _ => unarmed };
        var pusher = world.SpawnUnit("SHIP", 1, FixVec2.CellCenter(5, 5), stats: unarmed);
        var shooter = world.SpawnUnit("SHIP", 1, FixVec2.CellCenter(7, 5), heading: 32768, stats: ship);
        var enemy = world.SpawnUnit("SHIP", 2, FixVec2.CellCenter(2, 5), stats: new UnitStats { MaxHp = 100000, Speed = Fix.Zero, Movement = MovementClass.Naval });
        world.Step();
        Assert.Equal(enemy.Id, shooter.TargetId); // the enemy is in range behind it, so the hull is kept to it

        world.Issue(new MoveCommand(1, [pusher.Id], 12, 5));
        var ticks = 0;
        while (ticks < 60 * SimWorld.TicksPerSecond && !(pusher.Position.Cell == (12, 5) && !pusher.IsMoving && !pusher.StepActive))
        {
            world.Step();
            ticks++;
            AssertOneUnitToACell(world);
        }

        Assert.Equal((12, 5), pusher.Position.Cell);
        Assert.Equal((7, 4), shooter.Position.Cell);
    }

    [Theory]
    [InlineData(false)] // closed on the grid alone (a bridge that falls): only the unit's own look at its step notices
    [InlineData(true)] // a wall built on it: the ways through it are planned again at once
    public void A_cell_closed_while_the_unit_turns_for_it_ends_the_start(bool wall)
    {
        // Sent west from (10, 10) facing east, the unit reserves (9, 10) and turns 180° on the spot. That cell closed meanwhile (the
        // cell itself, not a corner) ends the start: the unit never drives into it, holds its own cell, and plans round.
        var world = World();
        var unit = Spawn(world, 10, 10);
        world.Issue(new MoveCommand(1, [unit.Id], 6, 10));
        for (var i = 0; i < 6; i++)
            world.Step();
        Assert.True(unit.StepActive);
        Assert.Equal("Start", KindOf(unit));
        Assert.Equal((9, 10), unit.StepTo);
        Assert.Equal(FixVec2.CellCenter(10, 10), unit.Position); // still turning

        if (wall)
            world.SpawnStructure("WALL", 2, (9, 10), 0, new UnitStats { MaxHp = 100, Structure = new StructureStats() }, [(9, 10)]);
        else
            world.Nav.Occupy(9, 10, true);
        for (var i = 0; i < 12; i++)
        {
            world.Step();
            // A wall puts the ways through it right at once; a cell closed on the grid alone is seen where the step is looked at
            // again, at the end of the 45° segment under way (the second one, ticks 6 to 9: the third step after the closing).
            if (wall || i >= 2)
                Assert.DoesNotContain((9, 10), Held(unit));
            Assert.True(unit.Position.X >= FixVec2.CellCenter(10, 10).X, $"tick {world.Tick}: drove into the closed cell, at {unit.Position}");
        }

        Assert.DoesNotContain((9, 10), unit.CurrentPath);
        Assert.Equal(0, world.UnitAt(SimWorld.SurfaceLayer, 9, 10));
        RunWhileMoving(world, 20 * SimWorld.TicksPerSecond, () =>
        {
            Assert.DoesNotContain((9, 10), Held(unit));
            AssertOneUnitToACell(world);
        });
        Assert.Equal((6, 10), unit.Position.Cell);
        Assert.Equal(FixVec2.CellCenter(6, 10), unit.Position);
    }

    [Fact]
    public void A_cell_closed_on_the_tick_the_turn_ends_still_ends_the_start()
    {
        // Sent south-east from (10, 10) facing east, the unit reserves (11, 11) and turns 45° in 4 ticks, the segment staged on the tick
        // of the order (the first step) and counted from the next. Closed after the fourth step, on the tick before the segment ends
        // and the unit would drive off, the cell ends the start all the same: the unit never drives into it and plans round.
        var world = World();
        var unit = Spawn(world, 10, 10);
        world.Issue(new MoveCommand(1, [unit.Id], 14, 14));
        for (var i = 0; i < 4; i++)
            world.Step();
        Assert.Equal("Start", KindOf(unit));
        Assert.Equal((11, 11), unit.StepTo);
        Assert.Equal(3 * 2048, unit.Heading); // three of the segment's four ticks turned; the last is next
        Assert.Equal(FixVec2.CellCenter(10, 10), unit.Position);

        world.Nav.Occupy(11, 11, true);
        world.Step();
        Assert.DoesNotContain((11, 11), Held(unit));
        RunWhileMoving(world, 20 * SimWorld.TicksPerSecond, () =>
        {
            Assert.DoesNotContain((11, 11), Held(unit));
            AssertOneUnitToACell(world);
        });
        Assert.Equal(FixVec2.CellCenter(14, 14), unit.Position);
    }

    [Theory]
    [InlineData(false)] // the stop order
    [InlineData(true)] // hold position, the scripts' Stop (HaltUnit, as for the start of ground fire)
    public void A_stop_during_the_turn_on_the_spot_keeps_the_unit_on_its_cell(bool hold)
    {
        // Sent west, the unit turns 180° on the spot before it moves; stopped meanwhile, it gives the start up where it stands instead
        // of finishing the turn, driving a cell west and stopping there.
        var world = World();
        var unit = Spawn(world, 20, 20);
        world.Issue(new MoveCommand(1, [unit.Id], 15, 20));
        for (var i = 0; i < 5; i++)
            world.Step();
        Assert.Equal("Start", KindOf(unit));

        world.Issue(hold ? new HoldPositionCommand(1, [unit.Id]) : new StopCommand(1, [unit.Id]));
        for (var i = 0; i < 40; i++)
        {
            world.Step();
            Assert.Equal(new[] { (20, 20) }, Held(unit));
            Assert.Equal(FixVec2.CellCenter(20, 20), unit.Position);
        }

        Assert.False(unit.StepActive);
        Assert.Equal(0, world.UnitAt(SimWorld.SurfaceLayer, 19, 20));
    }

    [Fact]
    public void An_escort_whose_escorted_unit_is_gone_during_its_turn_on_the_spot_keeps_its_cell()
    {
        // The escorted unit lies far to the west along a one-cell lane, so the escort turns 180° on the spot before it moves. A unit in
        // its way holds the start back until tick 27, so the turn (16 ticks) is still going at the script's cycle of tick 41, where
        // the escorted unit, destroyed meanwhile, is found gone: the escort goes idle where it stands and frees the cell it had
        // reserved, instead of finishing the turn, driving a cell west and stopping there.
        var world = World();
        for (var x = 0; x < 40; x++)
        {
            world.Nav.Occupy(x, 19, true);
            world.Nav.Occupy(x, 21, true);
        }

        var convoy = Spawn(world, 5, 20);
        var blocker = Spawn(world, 19, 20);
        var unit = Spawn(world, 20, 20);
        world.Issue(new EscortCommand(1, [unit.Id], convoy.Id));
        for (var i = 0; i < 26; i++)
            world.Step();
        Assert.Equal("none", KindOf(unit)); // held back by the unit in its way

        world.ScriptKillUnit(blocker.Id);
        world.ScriptKillUnit(convoy.Id);
        for (var i = 0; i < 14; i++)
            world.Step();
        Assert.Equal("Start", KindOf(unit)); // turning for the start, the cell to the west held
        Assert.Equal(FixVec2.CellCenter(20, 20), unit.Position);
        Assert.Contains((19, 20), Held(unit));
        world.Step(); // the 41st tick is the cycle, the turn still going
        Assert.Equal(41, world.Tick);
        for (var i = 0; i < 40; i++)
        {
            Assert.Equal(new[] { (20, 20) }, Held(unit));
            Assert.Equal(FixVec2.CellCenter(20, 20), unit.Position);
            world.Step();
        }

        Assert.Equal(UnitOrder.Idle, unit.Order);
        Assert.False(unit.StepActive);
        Assert.Equal(0, world.UnitAt(SimWorld.SurfaceLayer, 19, 20));
    }

    [Fact]
    public void A_retreat_ordered_again_on_every_tick_of_its_turn_still_turns_and_drives_off()
    {
        // The enemy stands east, so the flight leads west and the unit turns 180° on the spot first. A retreat that starts anew on every
        // tick (a script's OnHit calls the same StartRetreat on every hit) must not give the start up each time, or the unit never
        // turns and never drives off.
        var world = World();
        var gun = new WeaponStats { Id = "GUN3", Range = Fix.FromInt(3), Damage = 20, ShootDelay = 10, MagazineSize = 1, AmmoType = 4 };
        var stats = new UnitStats { MaxHp = 100, Speed = Tank.Speed, MoveDelay = 12, TurnRate = 65536, SightRadius = 8, Weapons = [gun] };
        var unit = Spawn(world, 20, 20, stats);
        world.SpawnUnit("ENEMY", 2, FixVec2.CellCenter(24, 20), stats: new UnitStats { MaxHp = 1000 });
        world.Issue(new SetStanceCommand(1, [unit.Id], StanceKind.Script, (int)UnitScript.Advanced));
        world.Issue(new SetStanceCommand(1, [unit.Id], StanceKind.Fire, (int)FireMode.HoldFire));
        world.Step();

        var left = false;
        for (var i = 0; i < 60 && !left; i++)
        {
            world.Issue(new RetreatCommand(1, [unit.Id]));
            world.Step();
            Assert.Equal(UnitOrder.Retreat, unit.Order);
            left = unit.Position != FixVec2.CellCenter(20, 20);
        }

        Assert.True(left, $"still on its cell after {world.Tick} ticks, step {KindOf(unit)}");
        Assert.True(unit.Position.X < FixVec2.CellCenter(20, 20).X); // away from the enemy
    }

    [Fact]
    public void A_malformed_step_in_a_snapshot_is_bounded()
    {
        // A step of no length (a crossing that would divide by it), one off the map, one with a remainder that would wrap round, a
        // crossing between two cells that are not neighbours, a step that lasts for ever and one with a kind that is no number load
        // without breaking the world: the first lasts a tick, the second, the fourth and the sixth are dropped with their units set on
        // a cell centre, the third has a tick left, the fifth is cut to the longest segment the rules can make.
        var a = World();
        var ids = new[] { Spawn(a, 5, 5).Id, Spawn(a, 5, 9).Id, Spawn(a, 5, 13).Id, Spawn(a, 5, 17).Id, Spawn(a, 5, 21).Id, Spawn(a, 5, 25).Id };
        a.Issue(new MoveCommand(1, ids, 12, 9));
        for (var i = 0; i < 3; i++)
            a.Step();
        var snapshot = a.CaptureSnapshot();
        var stepping = snapshot.Entities.Where(e => e.Activity?.Step != null).ToList();
        Assert.Equal(6, stepping.Count);
        stepping[0].Activity!.Step = "5,5,6,5,0,128,4,2,0,0";
        stepping[1].Activity!.Step = "500,9,501,9,12,6,4,1,0,0";
        stepping[2].Activity!.Step = "5,13,6,13,768,-2147483648,4,1,0,0";
        stepping[3].Activity!.Step = "5,5,20,20,768,768,4,2,0,0"; // a crossing from (5, 5) to (20, 20)
        stepping[4].Activity!.Step = "5,21,6,21,2147483647,2147483647,4,1,0,0";
        stepping[5].Activity!.Step = "5,25,6,25,768,768,4,x,0,0";

        var b = World();
        var restored = b.ApplySnapshot(JsonSerializer.Deserialize<WorldSnapshot>(JsonSerializer.Serialize(snapshot))!);
        foreach (var row in new[] { 9, 17, 25 })
        {
            var dropped = restored.Single(u => u.Position.Cell == (5, row));
            Assert.False(dropped.StepActive);
            Assert.Equal(FixVec2.CellCenter(5, row), dropped.Position);
        }

        string[] StepOf(string from) => b.CaptureSnapshot().Entities.Single(e => e.Activity?.Step?.StartsWith(from) == true).Activity!.Step!.Split(',');
        var noLength = StepOf("5,5,6,5,");
        Assert.InRange(int.Parse(noLength[4]), 1, 64); // lasts a tick at the most (1/64 tick units)
        Assert.Equal("1", noLength[5]);
        var wrapped = StepOf("5,13,6,13,");
        Assert.Equal("768", wrapped[4]);
        Assert.InRange(int.Parse(wrapped[5]), 1, 64); // a tick left at the most

        var forEver = b.CaptureSnapshot().Entities.Single(e => e.Activity?.Step?.StartsWith("5,21,6,21,") == true).Activity!.Step!.Split(',');
        Assert.InRange(int.Parse(forEver[4]), 1, 255 * 3 * 17 / 8 * 64); // the longest segment: a delay of 255 ticks, tripled, at 17/8
        b.Step(); // a remainder that wrapped round would put its unit far off the map at once
        Assert.All(restored, u => Assert.True(b.Nav.InBounds(u.Position.Cell.X, u.Position.Cell.Y), $"unit {u.Id} at {u.Position}"));
        RunWhileMoving(b, 60 * SimWorld.TicksPerSecond, () => AssertOneUnitToACell(b));
        Assert.All(restored, u => Assert.Equal(FixVec2.CellCenter(u.Position.Cell.X, u.Position.Cell.Y), u.Position));
    }

    [Fact]
    public void A_malformed_segment_in_a_snapshot_is_dropped_not_coerced()
    {
        // Version 12 steps carry their segment: a line cut short after the kind, a stop whose cells differ or lie off the map, a kind
        // that is none of the four and a direction outside 0 to 7 are dropped (the unit set on its cell centre), not read as a plain
        // step or with the direction wrapped. A step of version 11 has no segment, whatever it carries after the band.
        var a = World();
        var ids = new[] { Spawn(a, 5, 5).Id, Spawn(a, 5, 9).Id, Spawn(a, 5, 13).Id, Spawn(a, 5, 17).Id, Spawn(a, 5, 21).Id, Spawn(a, 5, 25).Id };
        a.Issue(new MoveCommand(1, ids, 12, 9));
        for (var i = 0; i < 3; i++)
            a.Step();
        var snapshot = a.CaptureSnapshot();
        var stepping = snapshot.Entities.Where(e => e.Activity?.Step != null).ToList();
        Assert.Equal(6, stepping.Count);
        Assert.All(stepping, e => Assert.Equal(10, e.Activity!.Step!.Split(',').Length));
        var older = JsonSerializer.Deserialize<WorldSnapshot>(JsonSerializer.Serialize(snapshot))!;
        older.Version = 11; // the same ten fields

        stepping[0].Activity!.Step = "5,5,6,5,768,768,4,1"; // a start with no direction (eight fields)
        stepping[1].Activity!.Step = "5,10,5,9,768,768,4,3,0,0"; // a stop from another cell
        stepping[2].Activity!.Step = "500,13,5,13,768,768,4,3,0,0"; // a stop from off the map
        stepping[3].Activity!.Step = "5,17,6,17,768,768,4,7,0,0"; // a kind of 7
        stepping[4].Activity!.Step = "5,21,6,21,768,768,4,2,9,0"; // a direction of 9
        stepping[5].Activity!.Step = "5,25,6,25,768,768,4,1,0,0"; // a start, in order

        var b = World();
        var restored = b.ApplySnapshot(JsonSerializer.Deserialize<WorldSnapshot>(JsonSerializer.Serialize(snapshot))!);
        foreach (var row in new[] { 5, 9, 13, 17, 21 })
        {
            var dropped = restored.Single(u => u.Position.Cell == (5, row));
            Assert.False(dropped.StepActive, $"row {row}");
            Assert.Equal(FixVec2.CellCenter(5, row), dropped.Position);
        }

        var kept = restored.Single(u => u.Position.Cell == (5, 25));
        Assert.True(kept.StepActive);
        Assert.Equal("Start", KindOf(kept));
        RunWhileMoving(b, 60 * SimWorld.TicksPerSecond, () => AssertOneUnitToACell(b));

        var c = World();
        var olderRestored = c.ApplySnapshot(older);
        Assert.Contains(olderRestored, u => u.StepActive);
        Assert.All(olderRestored.Where(u => u.StepActive), u => Assert.Equal("Plain", KindOf(u)));
    }

    [Fact]
    public void A_malformed_push_mark_in_a_snapshot_drops_the_step()
    {
        // The push mark is the tenth field of a version 12 step: a step without it, a mark other than 0 or 1 and a mark of 1 on a
        // crossing are dropped (the unit set on its cell centre), not read as a start no push began; a start marked 1 is a push.
        var a = World();
        var ids = new[] { Spawn(a, 5, 5).Id, Spawn(a, 5, 9).Id, Spawn(a, 5, 13).Id, Spawn(a, 5, 17).Id };
        a.Issue(new MoveCommand(1, ids, 12, 9));
        for (var i = 0; i < 3; i++)
            a.Step();
        var snapshot = a.CaptureSnapshot();
        var stepping = snapshot.Entities.Where(e => e.Activity?.Step != null).ToList();
        Assert.Equal(4, stepping.Count);
        stepping[0].Activity!.Step = "5,5,6,5,768,768,4,1,0"; // no push mark (nine fields)
        stepping[1].Activity!.Step = "5,9,6,9,768,768,4,1,0,2"; // a mark of 2
        stepping[2].Activity!.Step = "5,13,6,13,768,768,4,2,0,1"; // a crossing marked as a push
        stepping[3].Activity!.Step = "5,17,6,17,768,768,4,1,0,1"; // a pushed start, in order

        var b = World();
        var restored = b.ApplySnapshot(JsonSerializer.Deserialize<WorldSnapshot>(JsonSerializer.Serialize(snapshot))!);
        foreach (var row in new[] { 5, 9, 13 })
        {
            var dropped = restored.Single(u => u.Position.Cell == (5, row));
            Assert.False(dropped.StepActive, $"row {row}");
            Assert.Equal(FixVec2.CellCenter(5, row), dropped.Position);
        }

        var pushed = restored.Single(u => u.Position.Cell == (5, 17));
        Assert.True(pushed.StepActive);
        Assert.Equal("Start", KindOf(pushed));
    }

    [Fact]
    public void A_path_index_out_of_range_in_a_snapshot_drops_the_path_instead_of_crashing_the_tick()
    {
        var a = World();
        var ids = new[] { Spawn(a, 5, 5).Id, Spawn(a, 5, 9).Id };
        a.Issue(new MoveCommand(1, ids, 20, 9));
        for (var i = 0; i < 3; i++)
            a.Step();
        var snapshot = a.CaptureSnapshot();
        var moving = snapshot.Entities.Where(e => e.Activity is { Path: { Length: > 0 } }).ToList();
        Assert.Equal(2, moving.Count);
        moving[0].Activity!.PathIndex = 1000; // past the end of its way
        moving[1].Activity!.PathIndex = -3;
        var dropped = moving.Select(e => e.Id).ToList();

        var b = World();
        b.ApplySnapshot(JsonSerializer.Deserialize<WorldSnapshot>(JsonSerializer.Serialize(snapshot))!);
        Assert.All(dropped, id => Assert.Empty(b.Find(id)!.CurrentPath));
        for (var i = 0; i < 100; i++)
        {
            b.Step(); // the first step of a way read past its end would throw
            AssertOneUnitToACell(b);
        }
    }

    [Fact]
    public void A_negative_path_index_with_no_way_in_a_snapshot_does_not_crash_a_start()
    {
        // A unit turning for its start, saved with its way emptied and a negative index: the index is set back, so the start's rule
        // (kept only while the way leads through the reserved cell) does not read the way at -1; the start is given up.
        var a = World();
        var unit = Spawn(a, 20, 20);
        a.Issue(new MoveCommand(1, [unit.Id], 15, 20));
        for (var i = 0; i < 3; i++)
            a.Step();
        Assert.Equal("Start", KindOf(unit));
        var snapshot = a.CaptureSnapshot();
        var activity = snapshot.Entities.Single(e => e.Id == unit.Id).Activity!;
        activity.Path = null;
        activity.PathIndex = -1;

        var b = World();
        b.ApplySnapshot(JsonSerializer.Deserialize<WorldSnapshot>(JsonSerializer.Serialize(snapshot))!);
        for (var i = 0; i < 100; i++)
        {
            b.Step();
            AssertOneUnitToACell(b);
        }

        Assert.False(b.Find(unit.Id)!.StepActive);
    }

    [Fact]
    public void A_step_saved_for_a_unit_that_cannot_move_is_dropped()
    {
        // A step in a snapshot of a unit whose type has no speed and no movement delay (one StepGround never moves) would divide by
        // its speed when the start begins to drive: the step is dropped and the unit set on its cell's centre.
        var a = World();
        var unit = Spawn(a, 20, 20);
        a.Issue(new MoveCommand(1, [unit.Id], 25, 20));
        for (var i = 0; i < 3; i++)
            a.Step();
        Assert.True(unit.StepActive);
        var snapshot = a.CaptureSnapshot();

        var still = new UnitStats { MaxHp = 100, Speed = Fix.Zero, TurnRate = 65536 };
        var b = new SimWorld(new NavGrid(40, 40), seed: 9) { StatsResolver = _ => still };
        b.ApplySnapshot(JsonSerializer.Deserialize<WorldSnapshot>(JsonSerializer.Serialize(snapshot))!);
        var restored = b.Find(unit.Id)!;
        Assert.False(restored.StepActive);
        Assert.Equal(FixVec2.CellCenter(20, 20), restored.Position);
        for (var i = 0; i < 100; i++)
            b.Step();
    }

    [Fact]
    public void A_step_longer_than_the_rules_can_make_is_cut_when_it_is_staged_so_a_saved_one_restores_unchanged()
    {
        // A unit with a speed only (no movement delay) and a tiny one would stage a step far longer than a delay of 255 ticks tripled
        // at 17/8; the restore bounds a saved step by that, so the live one must be bound by it too, or the world restored differs
        // from the one saved.
        var slow = new UnitStats { MaxHp = 100, Speed = Fix.FromRatio(1, 200), TurnRate = 65536 };
        var a = World();
        var unit = Spawn(a, 20, 20, slow);
        a.Issue(new MoveCommand(1, [unit.Id], 25, 20));
        for (var i = 0; i < 3; i++)
            a.Step();
        Assert.True(unit.StepActive);
        var snapshot = a.CaptureSnapshot();
        var step = snapshot.Entities.Single(e => e.Id == unit.Id).Activity!.Step!.Split(',');
        Assert.Equal(255 * 3 * 17 / 8 * 64, int.Parse(step[4])); // 4000 ticks a cell would have been: cut to the longest segment (1625)

        var b = World();
        b.SpawnUnit("TANK", 1, FixVec2.CellCenter(5, 5), stats: slow);
        b.ApplySnapshot(JsonSerializer.Deserialize<WorldSnapshot>(JsonSerializer.Serialize(snapshot))!);
        Assert.Equal(a.StateHash(), b.StateHash());
        for (var i = 0; i < 20; i++)
        {
            a.Step();
            b.Step();
            Assert.Equal(a.StateHash(), b.StateHash());
        }
    }

    [Fact]
    public void A_new_order_during_the_turn_on_the_spot_starts_from_the_cell_the_unit_stands_on()
    {
        // Sent west, the unit turns 180° on the spot before it moves. A new order east after a few ticks of that turn takes over at
        // once: the unit turns back and goes east, instead of finishing the turn, the start and a stop one cell the wrong way.
        var world = World();
        var unit = Spawn(world, 20, 20);
        world.Issue(new MoveCommand(1, [unit.Id], 15, 20));
        for (var i = 0; i < 5; i++)
            world.Step();
        Assert.Equal("Start", KindOf(unit));
        Assert.Equal((19, 20), unit.StepTo);
        Assert.NotEqual(0, unit.Heading); // turned away from the east already

        world.Issue(new MoveCommand(1, [unit.Id], 25, 20));
        var ticks = 0;
        do
        {
            world.Step();
            ticks++;
            Assert.True(unit.Position.X >= FixVec2.CellCenter(20, 20).X, $"tick {world.Tick}: went west to {unit.Position}");
            Assert.False(unit.StepActive && unit.StepTo.X < 20, $"tick {world.Tick}: stepping west to {unit.StepTo}");
            AssertOneUnitToACell(world);
        }
        while (ticks < 200 && unit.IsMoving);

        Assert.Equal(FixVec2.CellCenter(25, 20), unit.Position);
        // The order came on the tick after the first segment ended and the second (45° → 90°, 4 ticks) was staged: that one is finished
        // (4 ticks), the turn back from 90° to 0° takes two segments (8), then a start, four crossings and a stop (12 ticks each).
        Assert.Equal(4 + 2 * 4 + 12 * 6, ticks);
    }

    [Fact]
    public void A_new_way_through_the_cell_the_unit_turns_for_keeps_the_turn()
    {
        // A way planned again during the turn on the spot that still goes through the reserved cell (a goal further on, an escort
        // following a moving unit) keeps the start: the unit turns on and goes, instead of starting the turn over.
        var world = World();
        var unit = Spawn(world, 20, 20);
        world.Issue(new MoveCommand(1, [unit.Id], 15, 20));
        for (var i = 0; i < 5; i++)
            world.Step();
        Assert.Equal("Start", KindOf(unit));
        var heading = unit.Heading;

        world.Issue(new MoveCommand(1, [unit.Id], 12, 20));
        world.Step();
        Assert.Equal("Start", KindOf(unit));
        Assert.Equal((19, 20), unit.StepTo);
        Assert.Equal((19, 20), unit.CurrentPath[0]);
        Assert.True(System.Math.Abs(BinaryAngle.Delta(unit.Heading, 32768)) < System.Math.Abs(BinaryAngle.Delta(heading, 32768)), "the turn went on");
        RunWhileMoving(world, 20 * SimWorld.TicksPerSecond);
        Assert.Equal(FixVec2.CellCenter(12, 20), unit.Position);
    }

    [Fact]
    public void A_unit_given_away_in_the_middle_of_a_step_comes_to_rest_on_a_cell_centre()
    {
        // The copy a script makes keeps the segment (its start, a crossing or its stop) and finishes it without a way on: it stops on the
        // centre of a cell, holds its cells alone, and a world saved and restored on the way goes on exactly.
        var seen = new HashSet<string>();
        for (var at = 1; at <= 100; at += 3)
        {
            var world = World();
            var original = world.SpawnUnit("TANK", 1, FixVec2.CellCenter(5, 20), heading: 16384, stats: Tank); // facing south: a turn of 90° first
            world.Issue(new MoveCommand(1, [original.Id], 12, 20));
            for (var i = 0; i < at; i++)
                world.Step();
            if (!original.StepActive)
                continue; // between two segments of a stop
            seen.Add(KindOf(original) + (KindOf(original) == "Start" && original.Heading != 0 ? " turning" : ""));
            var copy = world.ScriptTransferUnit(original.Id, 2)!;
            Assert.True(copy.StepActive);

            var json = JsonSerializer.Serialize(world.CaptureSnapshot());
            var restored = World();
            restored.SpawnUnit("TANK", 1, FixVec2.CellCenter(5, 5), stats: Tank);
            restored.ApplySnapshot(JsonSerializer.Deserialize<WorldSnapshot>(json)!);
            Assert.Equal(world.StateHash(), restored.StateHash());

            for (var i = 0; i < 100 && (copy.StepActive || copy.IsMoving); i++)
            {
                world.Step();
                restored.Step();
                AssertOneUnitToACell(world);
                Assert.Equal(world.StateHash(), restored.StateHash());
            }

            Assert.False(copy.StepActive);
            Assert.Equal(FixVec2.CellCenter(copy.Position.Cell.X, copy.Position.Cell.Y), copy.Position);
            Assert.Equal(new[] { copy.Position.Cell }, Held(copy));
            Assert.Equal(copy.Id, world.UnitAt(SimWorld.SurfaceLayer, copy.Position.Cell.X, copy.Position.Cell.Y));
        }

        Assert.Contains("Start turning", seen);
        Assert.Contains("Start", seen);
        Assert.Contains("Cross", seen);
        Assert.Contains("Stop", seen);
    }

    [Fact]
    public void A_version_11_world_saved_under_way_finishes_its_steps_from_centre_to_centre()
    {
        // The steps of a snapshot from before the segments have seven fields (no segment, no entry direction): the units go on as plain
        // steps from centre to centre, come to rest on a cell centre and arrive.
        var a = World();
        var ids = Enumerable.Range(0, 4).Select(i => Spawn(a, 5, 5 + i * 2).Id).ToList();
        a.Issue(new MoveCommand(1, ids, 30, 20));
        for (var i = 0; i < 37; i++)
            a.Step();
        var snapshot = a.CaptureSnapshot();
        snapshot.Version = 11;
        var stepping = 0;
        foreach (var e in snapshot.Entities.Where(e => e.Activity?.Step != null))
        {
            var fields = e.Activity!.Step!.Split(',');
            Assert.Equal(10, fields.Length);
            e.Activity.Step = string.Join(',', fields.Take(7));
            e.Activity.Turn = null; // nor did it have a turn segment
            stepping++;
        }

        Assert.True(stepping > 0);
        var b = World();
        var restored = b.ApplySnapshot(JsonSerializer.Deserialize<WorldSnapshot>(JsonSerializer.Serialize(snapshot))!);
        Assert.All(restored.Where(u => u.StepActive), u => Assert.Equal("Plain", KindOf(u)));
        RunWhileMoving(b, 60 * SimWorld.TicksPerSecond, () => AssertOneUnitToACell(b));
        Assert.All(restored, u =>
        {
            Assert.False(u.StepActive);
            Assert.Equal(FixVec2.CellCenter(u.Position.Cell.X, u.Position.Cell.Y), u.Position);
            Assert.True(System.Math.Abs(u.Position.Cell.X - 30) <= 2 && System.Math.Abs(u.Position.Cell.Y - 20) <= 2, $"unit {u.Id} at {u.Position.Cell}");
        });
    }

    [Fact]
    public void Three_diagonal_segments_and_a_stop_take_the_originals_60_ticks()
    {
        // At 12 ticks a straight step a diagonal segment lasts ⌊12 × 11 / 8⌋ = ⌊16.5⌋ = 16 ticks (Earth2150.exe 0x4AA3CB fixes whole
        // ticks when it starts, nothing carries over), so a start, two crossings and the stop take 3 × 16 + 12 = 60 ticks after the
        // order's. The half ticks carried before made it ⌈3 × 16.5 + 12⌉ = 62.
        var world = World();
        var tank = world.SpawnUnit("TANK", 1, FixVec2.CellCenter(10, 10), heading: 8192, stats: Tank); // facing south-east
        world.Issue(new MoveCommand(1, [tank.Id], 13, 13));
        Assert.Equal(1 + 3 * 16 + 12, RunWhileMoving(world, 200));
        Assert.Equal(FixVec2.CellCenter(13, 13), tank.Position);
    }

    [Theory]
    [InlineData(false)] // the stop order
    [InlineData(true)] // a new way that leads elsewhere
    public void A_start_given_up_in_the_middle_of_a_turn_segment_frees_its_cell_but_finishes_the_segment(bool newWay)
    {
        // Sent south-east from (20, 20) facing east, the unit turns 45° in one segment of 4 ticks (staged on the tick of the order,
        // counted from the next: ticks 2 to 5). The order on tick 3, the segment's second tick, gives the start up: the cell it
        // reserved is free at once, but the segment is finished (the port's choice [H]): the hull keeps turning
        // 2048 a tick, and the unit stays on its centre, not at rest, until the heading is 8192 on tick 5.
        var world = World();
        var unit = Spawn(world, 20, 20);
        world.Issue(new MoveCommand(1, [unit.Id], 21, 21));
        world.Step();
        world.Step();
        Assert.Equal(2048, unit.Heading);
        Assert.Equal(unit.Id, world.UnitAt(SimWorld.SurfaceLayer, 21, 21)); // reserved while the start is on

        world.Issue(newWay ? new MoveCommand(1, [unit.Id], 14, 20) : new StopCommand(1, [unit.Id]));
        world.Step(); // tick 3
        Assert.Equal(0, world.UnitAt(SimWorld.SurfaceLayer, 21, 21)); // freed at once
        Assert.Equal(new[] { (20, 20) }, Held(unit));
        Assert.True(unit.StepActive); // the turn is not at rest
        Assert.Equal(4096, unit.Heading);
        Assert.Equal(FixVec2.CellCenter(20, 20), unit.Position);

        world.Step(); // tick 4
        Assert.True(unit.StepActive);
        Assert.Equal(6144, unit.Heading);
        world.Step(); // tick 5: the segment ends on its end heading
        Assert.Equal(8192, unit.Heading);
        Assert.Equal(FixVec2.CellCenter(20, 20), unit.Position);
        Assert.Equal(0, world.UnitAt(SimWorld.SurfaceLayer, 21, 21));
        if (!newWay)
        {
            Assert.Equal(new[] { (20, 20) }, Held(unit));
            Assert.False(unit.StepActive); // at rest from tick 5, and nothing staged
            for (var i = 0; i < 20; i++)
            {
                world.Step();
                Assert.False(unit.StepActive);
                Assert.Equal(FixVec2.CellCenter(20, 20), unit.Position);
            }
        }
        else
        {
            // The new way west turns on from where this segment ended (8192 → 32768: three more segments, staged on tick 5 and counted
            // from tick 6), not before it ended.
            Assert.Equal((19, 20), unit.StepTo);
            RunWhileMoving(world, 200);
            Assert.Equal(FixVec2.CellCenter(14, 20), unit.Position);
        }

        // A world saved in the middle of the finishing segment goes on exactly (the segment is saved and hashed).
        var a = World();
        var turning = Spawn(a, 20, 20);
        a.Issue(new MoveCommand(1, [turning.Id], 21, 21));
        a.Step();
        a.Step();
        a.Issue(new StopCommand(1, [turning.Id]));
        a.Step();
        Assert.True(turning.StepActive);
        var b = World();
        Spawn(b, 5, 5);
        b.ApplySnapshot(JsonSerializer.Deserialize<WorldSnapshot>(JsonSerializer.Serialize(a.CaptureSnapshot()))!);
        Assert.Equal(a.StateHash(), b.StateHash());
        for (var i = 0; i < 8; i++)
        {
            a.Step();
            b.Step();
            Assert.Equal(a.StateHash(), b.StateHash());
        }

        Assert.False(turning.StepActive);
        Assert.Equal(8192, turning.Heading);
    }

    [Fact]
    public void A_start_given_up_during_a_turn_segment_does_not_stage_a_step_until_it_ends()
    {
        // Ordered south-east and then on straight east again on the segment's second tick, the unit must not begin a start for the new
        // way before the segment under way ends on tick 5: its hull keeps its pace, and the first segment of the way back is staged
        // on tick 5 and counts from tick 6 (8192 → 0 in 4 ticks, then the start).
        var world = World();
        var unit = Spawn(world, 20, 20);
        world.Issue(new MoveCommand(1, [unit.Id], 21, 21));
        world.Step();
        world.Step();
        world.Issue(new MoveCommand(1, [unit.Id], 25, 20));
        world.Step(); // tick 3
        for (var tick = 4; tick <= 5; tick++)
        {
            world.Step();
            Assert.Equal(FixVec2.CellCenter(20, 20), unit.Position);
        }

        Assert.Equal(8192, unit.Heading); // the segment ended
        world.Step(); // tick 6: the way back turns
        Assert.Equal(8192 - 2048, unit.Heading);
        RunWhileMoving(world, 200);
        Assert.Equal(FixVec2.CellCenter(25, 20), unit.Position);
    }

    [Fact]
    public void A_harvest_order_during_the_turn_gives_the_start_up_instead_of_driving_a_cell()
    {
        // The harvest order clears the way without a word to the start (as the repair, delivery and tunnel orders do): a start the
        // unit has not begun to drive is kept only while its way leads on through the reserved cell, so the unit holds its cell and
        // finishes the turn segment under way, instead of turning on, driving a cell west and stopping there.
        var harvester = new UnitStats
        {
            MaxHp = 100, Speed = Tank.Speed, MoveDelay = 12, TurnRate = 65536,
            Harvest = new HarvestStats { Mode = HarvestMode.Dig, Capacity = 2, TicksPerContainer = 10 },
        };
        var world = World();
        var unit = Spawn(world, 20, 20, harvester);
        world.Issue(new MoveCommand(1, [unit.Id], 15, 20));
        for (var i = 0; i < 5; i++)
            world.Step();
        Assert.Equal("Start", KindOf(unit));
        Assert.Equal((19, 20), unit.StepTo);

        world.Issue(new HarvestCommand(1, [unit.Id]));
        for (var i = 0; i < 40; i++)
        {
            world.Step();
            Assert.Equal(new[] { (20, 20) }, Held(unit));
            Assert.Equal(FixVec2.CellCenter(20, 20), unit.Position);
        }

        Assert.False(unit.StepActive);
        Assert.Equal(0, world.UnitAt(SimWorld.SurfaceLayer, 19, 20));
    }

    [Fact]
    public void A_chaser_whose_target_died_during_its_turn_does_not_drive_off_on_the_old_order()
    {
        // The target lies far to the west, so the attacker turns 180° on the spot first. Destroyed meanwhile, it ends the attack before
        // the step advances: the start is given up, the unit holds its cell and goes idle, instead of turning on, driving a cell
        // and only then finding the target gone.
        var gun = new WeaponStats { Id = "GUN", Range = Fix.FromInt(6), Damage = 10, ShootDelay = 10 };
        var attackerStats = new UnitStats { MaxHp = 100, Speed = Tank.Speed, MoveDelay = 12, TurnRate = 65536, SightRadius = 30, Weapons = [gun] };
        var world = World();
        var attacker = Spawn(world, 20, 20, attackerStats);
        var target = world.SpawnUnit("TANK", 2, FixVec2.CellCenter(5, 20), stats: new UnitStats { MaxHp = 100000, Speed = Fix.Zero });
        world.Issue(new AttackCommand(1, [attacker.Id], target.Id));
        for (var i = 0; i < 5; i++)
            world.Step();
        Assert.Equal("Start", KindOf(attacker));
        Assert.Equal(FixVec2.CellCenter(20, 20), attacker.Position);

        world.ScriptKillUnit(target.Id);
        for (var i = 0; i < 40; i++)
        {
            world.Step();
            Assert.Equal(new[] { (20, 20) }, Held(attacker));
            Assert.Equal(FixVec2.CellCenter(20, 20), attacker.Position);
        }

        Assert.Equal(UnitOrder.Idle, attacker.Order);
        Assert.False(attacker.StepActive);
        Assert.Equal(0, world.UnitAt(SimWorld.SurfaceLayer, 19, 20));
    }

    [Fact]
    public void A_patrol_ordered_again_on_every_tick_of_its_turn_still_turns_and_drives_off()
    {
        // The patrol leads west and the unit turns 180° on the spot first. The same order issued on every tick (a script or a computer
        // player repeating it) plans the same way through the cell it reserved, so it must keep the start, not give it up each time.
        var world = World();
        var unit = Spawn(world, 20, 20);
        var left = false;
        for (var i = 0; i < 60 && !left; i++)
        {
            world.Issue(new PatrolCommand(1, [unit.Id], 10, 20));
            world.Step();
            Assert.Equal(UnitOrder.Patrol, unit.Order);
            left = unit.Position != FixVec2.CellCenter(20, 20);
        }

        Assert.True(left, $"still on its cell after {world.Tick} ticks, step {KindOf(unit)}");
        Assert.True(unit.Position.X < FixVec2.CellCenter(20, 20).X);
    }

    [Fact]
    public void An_attack_order_during_the_turn_for_a_move_the_other_way_gives_the_old_start_up()
    {
        // Sent west, the unit turns 180° on the spot. Ordered to attack a target far to the east meanwhile, it must not finish the turn
        // and drive a cell west on the old way: the start is given up, the segment under way is finished on its cell, and the unit
        // goes east.
        var gun = new WeaponStats { Id = "GUN", Range = Fix.FromInt(6), Damage = 10, ShootDelay = 10 };
        var attackerStats = new UnitStats { MaxHp = 100, Speed = Tank.Speed, MoveDelay = 12, TurnRate = 65536, SightRadius = 30, Weapons = [gun] };
        var world = World();
        var attacker = Spawn(world, 20, 20, attackerStats);
        var target = world.SpawnUnit("TANK", 2, FixVec2.CellCenter(35, 20), stats: new UnitStats { MaxHp = 100000, Speed = Fix.Zero });
        world.Issue(new MoveCommand(1, [attacker.Id], 15, 20));
        for (var i = 0; i < 5; i++)
            world.Step();
        Assert.Equal("Start", KindOf(attacker));
        Assert.Equal((19, 20), attacker.StepTo);

        world.Issue(new AttackCommand(1, [attacker.Id], target.Id));
        var left = false;
        for (var i = 0; i < 100 && !left; i++)
        {
            world.Step();
            Assert.True(attacker.Position.X >= FixVec2.CellCenter(20, 20).X, $"tick {world.Tick}: went west to {attacker.Position}");
            Assert.False(attacker.StepActive && attacker.StepTo.X < 20, $"tick {world.Tick}: stepping west to {attacker.StepTo}");
            left = attacker.Position != FixVec2.CellCenter(20, 20);
            AssertOneUnitToACell(world);
        }

        Assert.True(left, "the attacker never set out");
        Assert.True(attacker.Position.X > FixVec2.CellCenter(20, 20).X);
    }

    [Theory]
    [InlineData(35)]
    [InlineData(5)]
    public void The_same_attack_ordered_on_every_tick_still_sets_out_towards_a_far_target(int targetX)
    {
        // A script or a player repeating one attack order every tick must not hold the unit on its cell: the repeated order keeps the
        // way, so the start is not given up and planned again each tick. One target lies ahead, the other behind (a turn first).
        var gun = new WeaponStats { Id = "GUN", Range = Fix.FromInt(6), Damage = 10, ShootDelay = 10 };
        var attackerStats = new UnitStats { MaxHp = 100, Speed = Tank.Speed, MoveDelay = 12, TurnRate = 65536, SightRadius = 30, Weapons = [gun] };
        var world = World();
        var attacker = Spawn(world, 20, 20, attackerStats);
        var target = world.SpawnUnit("TANK", 2, FixVec2.CellCenter(targetX, 20), stats: new UnitStats { MaxHp = 100000, Speed = Fix.Zero });
        var left = false;
        for (var i = 0; i < 100 && !left; i++)
        {
            world.Issue(new AttackCommand(1, [attacker.Id], target.Id));
            world.Step();
            Assert.Equal(UnitOrder.Attack, attacker.Order);
            left = attacker.Position != FixVec2.CellCenter(20, 20);
            AssertOneUnitToACell(world);
        }

        Assert.True(left, $"still on its cell after {world.Tick} ticks, step {KindOf(attacker)}");
        Assert.Equal(System.Math.Sign(targetX - 20), System.Math.Sign((attacker.Position.X - FixVec2.CellCenter(20, 20).X).Raw));
    }

    [Fact]
    public void A_disabled_unit_whose_way_was_cleared_during_its_turn_frees_the_cell_it_reserved()
    {
        // Hit by an ion weapon while it turns for its start and then given an order that clears its way (here a harvest order), the
        // unit stays frozen with its turn segment waiting, but holds only its own cell: the reserved one is free at once.
        var harvester = new UnitStats
        {
            MaxHp = 100, Speed = Tank.Speed, MoveDelay = 12, TurnRate = 65536,
            Harvest = new HarvestStats { Mode = HarvestMode.Dig, Capacity = 2, TicksPerContainer = 10 },
        };
        var world = World();
        var unit = Spawn(world, 20, 20, harvester);
        world.Issue(new MoveCommand(1, [unit.Id], 15, 20));
        for (var i = 0; i < 5; i++)
            world.Step();
        Assert.Equal("Start", KindOf(unit));
        Assert.Equal(unit.Id, world.UnitAt(SimWorld.SurfaceLayer, 19, 20));

        typeof(Unit).GetProperty(nameof(Unit.Electronics))!.SetValue(unit, Unit.ElectronicsCap); // its electronics do not recover
        Assert.True(unit.IsDisabled);
        world.Issue(new HarvestCommand(1, [unit.Id]));
        for (var i = 0; i < 20; i++)
        {
            world.Step();
            Assert.Equal(0, world.UnitAt(SimWorld.SurfaceLayer, 19, 20));
            Assert.Equal(new[] { (20, 20) }, Held(unit));
            Assert.Equal(FixVec2.CellCenter(20, 20), unit.Position);
        }
    }

    [Fact]
    public void A_cell_closed_between_the_staging_of_a_start_that_needs_no_turn_and_its_first_drive_ends_the_start()
    {
        // The unit faces east and is sent east: the start is staged with no turn on the tick of the order and drives from the next. The
        // cell closed on that tick (a bridge gone) is seen where the drive begins: the unit stays on its centre and plans round.
        var world = World();
        var unit = Spawn(world, 20, 20);
        world.Issue(new MoveCommand(1, [unit.Id], 25, 20));
        world.Step();
        Assert.Equal("Start", KindOf(unit));
        Assert.Equal((21, 20), unit.StepTo);
        Assert.Equal(FixVec2.CellCenter(20, 20), unit.Position);

        world.Nav.Occupy(21, 20, true);
        world.Step();
        Assert.Equal(FixVec2.CellCenter(20, 20), unit.Position);
        Assert.DoesNotContain((21, 20), Held(unit));
        RunWhileMoving(world, 30 * SimWorld.TicksPerSecond, () =>
        {
            Assert.DoesNotContain((21, 20), Held(unit));
            AssertOneUnitToACell(world);
        });
        Assert.Equal(FixVec2.CellCenter(25, 20), unit.Position);
    }

    /// <summary>The eight directions by eighths of a turn from east towards south, as the simulation's.</summary>
    private static readonly int[] OctantDx = [1, 1, 0, -1, -1, -1, 0, 1];
    private static readonly int[] OctantDy = [0, 1, 1, 1, 0, -1, -1, -1];

    [Theory]
    [InlineData(8)]
    [InlineData(12)]
    [InlineData(16)]
    [InlineData(20)]
    [InlineData(24)]
    [InlineData(160)] // slow ground (the slowest cells of the rules take about this): the steps between two ticks are tiny, so a tick can fall in the last sliver of a curve
    [InlineData(255)]
    public void A_unit_on_any_segment_stays_inside_the_cells_it_holds_on_every_curve(int delay)
    {
        // Along a way east, west, north-east and the rest, a new order under way turns the unit by 45°, 90° or 135° in either
        // direction as it crosses the cell it is about to enter. On every tick the unit is inside the cell it leaves or the one it
        // enters (the grid holds those two for it), where the curves touched a third next to the corner of a diagonal exit (at
        // 16 ticks a cell, from (18, 15) going east, the 135° arc to (17, 16) passed through (17, 15) just before its end).
        var tankOf = new UnitStats { MaxHp = 100, Speed = Fix.FromRatio(20, delay), MoveDelay = delay, TurnRate = 65536 };
        for (var entry = 0; entry < 8; entry++)
        {
            for (var exit = 0; exit < 8; exit++)
            {
                var turn = System.Math.Abs(((exit - entry + 4) & 7) - 4);
                if (turn is 0 or 4)
                    continue; // straight on, or a reversal (it stops, no curve)
                var world = World();
                var tank = world.SpawnUnit("TANK", 1, FixVec2.CellCenter(20, 20), heading: entry * 8192, stats: tankOf);
                world.Issue(new MoveCommand(1, [tank.Id], 20 + 12 * OctantDx[entry], 20 + 12 * OctantDy[entry]));
                var bend = (X: 20 + 3 * OctantDx[entry], Y: 20 + 3 * OctantDy[entry]);
                for (var i = 0; !(tank.StepActive && tank.StepTo == bend); i++)
                {
                    Assert.True(i < 20 * delay, $"entry {entry}: the unit never stepped to {bend}: at {tank.Position.Cell}");
                    world.Step();
                }

                world.Issue(new MoveCommand(1, [tank.Id], bend.X + 2 * OctantDx[exit], bend.Y + 2 * OctantDy[exit]));
                var ticks = 0;
                do
                {
                    world.Step();
                    ticks++;
                    var cell = tank.Position.Cell;
                    Assert.True(!tank.StepActive || cell == tank.StepFrom || cell == tank.StepTo,
                        $"entry {entry}, exit {exit}, tick {ticks}: at {tank.Position} on {KindOf(tank)} from {tank.StepFrom} to {tank.StepTo}");
                }
                while (ticks < 20 * delay && tank.IsMoving);

                Assert.Equal(FixVec2.CellCenter(bend.X + 2 * OctantDx[exit], bend.Y + 2 * OctantDy[exit]), tank.Position);
            }
        }
    }

    [Fact]
    public void A_diagonal_start_ends_on_the_corner_of_the_next_cell_without_grazing_a_third()
    {
        // The line from a centre to the corner entry of a diagonal start passes the cell beside the corner in its last sliver (the
        // entry place is 0xFF, not the edge, on one axis going north-east or south-west); a unit on the slowest ground, which moves
        // 1/350 of the line a tick, has a tick in it.
        var slow = new UnitStats { MaxHp = 100, Speed = Fix.FromRatio(20, 255), MoveDelay = 255, TurnRate = 65536 };
        foreach (var octant in new[] { 1, 3, 5, 7 })
        {
            var world = World();
            var tank = world.SpawnUnit("TANK", 1, FixVec2.CellCenter(20, 20), heading: octant * 8192, stats: slow);
            world.Issue(new MoveCommand(1, [tank.Id], 20 + OctantDx[octant], 20 + OctantDy[octant]));
            var checks = 0;
            do
            {
                world.Step(); // the order is queued until the first step: the unit is not moving before it
                checks++;
                var cell = tank.Position.Cell;
                Assert.True(!tank.StepActive || cell == tank.StepFrom || cell == tank.StepTo, $"octant {octant}, tick {world.Tick}: at {tank.Position}");
            }
            while (checks < 1000 && tank.IsMoving);

            Assert.True(checks > 300, $"octant {octant}: only {checks} ticks looked at"); // the start alone takes 11/8 of 255 ticks
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    public void A_start_ends_on_the_places_the_original_enters_a_cell_at(int octant)
    {
        // The original's entry places are 0x00 and 0xFF of the low byte (0x745CF4): going east or south the coordinate is the low edge
        // of the cell exactly, going west or north the high edge less 1/256 (place 0xFF), the centre on the axis the unit does not
        // move along. The start (12 ticks straight, 16 diagonally) ends on that point and the stop is staged there the same tick.
        var world = World();
        var tank = world.SpawnUnit("TANK", 1, FixVec2.CellCenter(20, 20), heading: octant * 8192, stats: Tank);
        var (dx, dy) = (OctantDx[octant], OctantDy[octant]);
        world.Issue(new MoveCommand(1, [tank.Id], 20 + dx, 20 + dy));
        for (var i = 0; i < 1 + (dx != 0 && dy != 0 ? 16 : 12); i++)
            world.Step();
        Assert.Equal("Stop", KindOf(tank));

        Fix Along(int cell, int direction) => direction > 0 ? Fix.FromInt(cell) : direction < 0 ? Fix.FromInt(cell) + Fix.FromRaw(Fix.OneRaw - Fix.OneRaw / 256) : Fix.FromInt(cell) + Fix.Half;
        Assert.Equal(new FixVec2(Along(20 + dx, dx), Along(20 + dy, dy)), tank.Position);
    }
}
