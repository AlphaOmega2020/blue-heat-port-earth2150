using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;
using Xunit;
using Xunit.Abstractions;

namespace Earth2150.Simulation.Tests;

/// <summary>
/// Movement scenarios on synthetic grids: units meeting head-on, groups through a chokepoint, buildings placed on a
/// path, group goals next to obstacles, aircraft.
/// </summary>
public class MovementScenarioTests(ITestOutputHelper output)
{
    private static UnitStats Mover(int cellsPerSecondTimes10) => new() { MaxHp = 100, Speed = Fix.FromRatio(cellsPerSecondTimes10, 10) };

    private static int RunUntilIdle(SimWorld world, int maxTicks)
    {
        world.Step(); // orders apply at the start of the next tick
        var tick = 1;
        for (; tick < maxTicks && world.Units.Any(u => !u.IsStructure && u.IsMoving); tick++)
            world.Step();
        return tick;
    }

    [Theory]
    [InlineData(10)]
    [InlineData(20)]
    [InlineData(40)]
    public void Units_meeting_head_on_in_the_open_pass_each_other(int speed)
    {
        var world = new SimWorld(new NavGrid(40, 20), seed: 1);
        var a = world.SpawnUnit("A", 1, FixVec2.CellCenter(5, 10), stats: Mover(speed));
        var b = world.SpawnUnit("B", 1, FixVec2.CellCenter(30, 10), stats: Mover(speed));
        world.Issue(new MoveCommand(1, [a.Id], 30, 10));
        world.Issue(new MoveCommand(1, [b.Id], 5, 10));
        var ticks = RunUntilIdle(world, 120 * SimWorld.TicksPerSecond);
        output.WriteLine($"speed {speed / 10.0}: {ticks} ticks, A at {a.Position.Cell}, B at {b.Position.Cell}");
        Assert.True(a.Position.Cell.X >= 29, $"A stuck at {a.Position.Cell}");
        Assert.True(b.Position.Cell.X <= 6, $"B stuck at {b.Position.Cell}");
    }

    [Theory]
    [InlineData(10)]
    [InlineData(20)]
    [InlineData(40)]
    public void Units_meeting_head_on_on_a_two_lane_bridge_pass_each_other(int speed)
    {
        // Water everywhere except a two-cell wide bridge (rows 9 and 10) from x = 2 to x = 37.
        var nav = new NavGrid(40, 20);
        for (var y = 0; y < 20; y++)
        {
            for (var x = 8; x < 32; x++)
            {
                if (y is 9 or 10)
                    continue;
                nav.SetWater(x, y, true);
                nav.SetTerrainCost(x, y, NavGrid.Blocked);
            }
        }

        var world = new SimWorld(nav, seed: 1);
        var a = world.SpawnUnit("A", 1, FixVec2.CellCenter(3, 10), stats: Mover(speed));
        var b = world.SpawnUnit("B", 1, FixVec2.CellCenter(36, 10), stats: Mover(speed));
        world.Issue(new MoveCommand(1, [a.Id], 36, 10));
        world.Issue(new MoveCommand(1, [b.Id], 3, 10));
        var ticks = RunUntilIdle(world, 120 * SimWorld.TicksPerSecond);
        output.WriteLine($"speed {speed / 10.0}: {ticks} ticks, A at {a.Position.Cell}, B at {b.Position.Cell}");
        Assert.True(a.Position.Cell.X >= 35, $"A stuck at {a.Position.Cell}");
        Assert.True(b.Position.Cell.X <= 4, $"B stuck at {b.Position.Cell}");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void Two_units_sent_to_the_same_cell_both_settle(int layout)
    {
        // Two harvesters driving to the same loading cell (the God Hill deadlock: separation pushed both back each tick
        // by as much as they moved, and the arrival rule measured progress before the push, so neither ever arrived).
        var world = new SimWorld(new NavGrid(30, 30), seed: 1);
        var (a, b) = layout switch
        {
            0 => (world.SpawnUnit("A", 1, FixVec2.CellCenter(10, 15), stats: Mover(17)), world.SpawnUnit("B", 1, FixVec2.CellCenter(20, 15), stats: Mover(17))),
            1 => (world.SpawnUnit("A", 1, FixVec2.CellCenter(10, 15), stats: Mover(17)), world.SpawnUnit("B", 1, FixVec2.CellCenter(9, 14), stats: Mover(17))),
            _ => (world.SpawnUnit("A", 1, FixVec2.CellCenter(15, 10), stats: Mover(22)), world.SpawnUnit("B", 1, FixVec2.CellCenter(20, 20), stats: Mover(14))),
        };
        world.Issue(new MoveCommand(1, [a.Id], 15, 15)); // one by one: the same goal cell, not two formation cells
        world.Issue(new MoveCommand(1, [b.Id], 15, 15));
        var ticks = RunUntilIdle(world, 60 * SimWorld.TicksPerSecond);
        output.WriteLine($"layout {layout}: settled after {ticks} ticks; A at {a.Position.X},{a.Position.Y}, B at {b.Position.X},{b.Position.Y}");
        Assert.False(a.IsMoving, $"A still moving at {a.Position.X},{a.Position.Y}");
        Assert.False(b.IsMoving, $"B still moving at {b.Position.X},{b.Position.Y}");
        Assert.True(ticks < 20 * SimWorld.TicksPerSecond, $"{ticks} ticks");
    }

    [Fact]
    public void A_group_squeezes_through_a_one_cell_gap()
    {
        // A wall at x = 20 with one gap at y = 10; 16 units cross it.
        var nav = new NavGrid(40, 20);
        for (var y = 0; y < 20; y++)
        {
            if (y != 10)
                nav.SetTerrainCost(20, y, NavGrid.Blocked);
        }

        var world = new SimWorld(nav, seed: 1);
        var ids = new List<int>();
        for (var i = 0; i < 16; i++)
            ids.Add(world.SpawnUnit("U", 1, FixVec2.CellCenter(4 + i % 4, 6 + i / 4), stats: Mover(20)).Id);
        world.Issue(new MoveCommand(1, ids, 32, 10));
        var ticks = RunUntilIdle(world, 180 * SimWorld.TicksPerSecond);
        output.WriteLine($"{ticks} ticks; west of the wall: {world.Units.Count(u => u.Position.Cell.X <= 20)}");
        Assert.All(world.Units, u => Assert.True(u.Position.Cell.X > 20, $"unit {u.Id} still at {u.Position.Cell}"));
    }

    [Fact]
    public void Units_behind_an_idle_unit_in_a_corridor_get_through()
    {
        // A one-cell corridor (row 10, x 10..29) with an idle unit in the middle.
        var nav = new NavGrid(40, 20);
        for (var y = 0; y < 20; y++)
        {
            for (var x = 10; x < 30; x++)
            {
                if (y != 10)
                    nav.SetTerrainCost(x, y, NavGrid.Blocked);
            }
        }

        var world = new SimWorld(nav, seed: 1);
        world.SpawnUnit("IDLE", 1, FixVec2.CellCenter(20, 10), stats: Mover(20));
        var movers = Enumerable.Range(0, 3).Select(i => world.SpawnUnit("M", 1, FixVec2.CellCenter(3 + i, 10), stats: Mover(20)).Id).ToList();
        world.Issue(new MoveCommand(1, movers, 35, 10));
        var ticks = RunUntilIdle(world, 120 * SimWorld.TicksPerSecond);
        output.WriteLine($"{ticks} ticks; " + string.Join(", ", world.Units.Select(u => $"{u.TypeId}{u.Id} {u.Position.Cell}")));
        Assert.All(world.Units.Where(u => u.TypeId == "M"), u => Assert.True(u.Position.Cell.X >= 30, $"unit {u.Id} at {u.Position.Cell}"));
    }

    [Fact]
    public void A_building_placed_on_a_path_is_driven_around()
    {
        var nav = new NavGrid(40, 20);
        var site = new UnitStats { MaxHp = 500, Cost = 10, BuildTicks = 1000, Speed = Fix.Zero, Structure = new StructureStats() };
        var world = new SimWorld(nav, seed: 1) { StatsResolver = b => b == "SITE" ? site : Mover(20) };
        world.SetMoney(2, 1000);
        var unit = world.SpawnUnit("U", 1, FixVec2.CellCenter(3, 10), stats: Mover(20));
        world.Issue(new MoveCommand(1, [unit.Id], 36, 10));
        world.Step();
        // Another player puts a 3×5 building across the row the unit drives along, well ahead of it.
        var footprint = new List<(int X, int Y)>();
        for (var y = 8; y <= 12; y++)
        {
            for (var x = 20; x <= 22; x++)
                footprint.Add((x, y));
        }

        world.Issue(new BuildCommand(2, [], "SITE", 21, 10, 0, footprint));
        var entered = new List<(int X, int Y)>();
        for (var tick = 0; tick < 60 * SimWorld.TicksPerSecond && (tick < 2 || unit.IsMoving); tick++)
        {
            world.Step();
            if (footprint.Contains(unit.Position.Cell))
                entered.Add(unit.Position.Cell);
        }

        Assert.Contains(world.Units, u => u.TypeId == "SITE");
        Assert.Empty(entered);
        Assert.Equal((36, 10), unit.Position.Cell);
    }

    [Fact]
    public void A_structure_spawned_on_a_path_is_driven_around()
    {
        var world = new SimWorld(new NavGrid(40, 20), seed: 1);
        var unit = world.SpawnUnit("U", 1, FixVec2.CellCenter(3, 10), stats: Mover(20));
        world.Issue(new MoveCommand(1, [unit.Id], 36, 10));
        world.Step();
        var footprint = new List<(int X, int Y)> { (20, 9), (20, 10), (20, 11), (21, 9), (21, 10), (21, 11) };
        world.SpawnStructure("SCRIPTED", 2, (20, 10), 0, new UnitStats { MaxHp = 500, Speed = Fix.Zero, Structure = new StructureStats() }, footprint);
        var entered = false;
        for (var tick = 0; tick < 60 * SimWorld.TicksPerSecond && unit.IsMoving; tick++)
        {
            world.Step();
            entered |= footprint.Contains(unit.Position.Cell);
        }

        Assert.False(entered, "the unit drove through the building");
        Assert.Equal((36, 10), unit.Position.Cell);
    }

    [Fact]
    public void Group_goals_next_to_a_river_stay_on_the_near_bank()
    {
        // A river (x 20..21) with a bridge far south at y = 38: 25 units ordered to the near bank must not be sent across.
        var nav = new NavGrid(40, 40);
        for (var y = 0; y < 40; y++)
        {
            if (y == 38)
                continue;
            for (var x = 20; x <= 21; x++)
            {
                nav.SetWater(x, y, true);
                nav.SetTerrainCost(x, y, NavGrid.Blocked);
            }
        }

        var world = new SimWorld(nav, seed: 1);
        var ids = new List<int>();
        for (var i = 0; i < 25; i++)
            ids.Add(world.SpawnUnit("U", 1, FixVec2.CellCenter(3 + i % 5, 3 + i / 5), stats: Mover(20)).Id);
        world.Issue(new MoveCommand(1, ids, 19, 6));
        world.Step();
        var across = world.Units.Where(u => u.CurrentPath.Count > 0 && u.CurrentPath[^1].X > 21).ToList();
        output.WriteLine($"{across.Count} units sent across: " + string.Join(", ", across.Select(u => $"{u.Id}->{u.CurrentPath[^1]} ({u.CurrentPath.Count} cells)")));
        Assert.Empty(across);
    }

    [Fact]
    public void Group_goals_next_to_a_cliff_stay_on_the_clicked_side()
    {
        // A plateau (x 22..39) behind a cliff line at x = 21 that is only reachable through a ramp at y = 2.
        var nav = new NavGrid(40, 40);
        for (var y = 3; y < 40; y++)
            nav.SetTerrainCost(21, y, NavGrid.Blocked);
        var world = new SimWorld(nav, seed: 1);
        var ids = new List<int>();
        for (var i = 0; i < 20; i++)
            ids.Add(world.SpawnUnit("U", 1, FixVec2.CellCenter(3 + i % 5, 30 + i / 5), stats: Mover(20)).Id);
        world.Issue(new MoveCommand(1, ids, 19, 30));
        world.Step();
        var up = world.Units.Where(u => u.CurrentPath.Count > 0 && u.CurrentPath[^1].X > 21).ToList();
        output.WriteLine($"{up.Count} units sent onto the plateau: " + string.Join(", ", up.Select(u => $"{u.Id}->{u.CurrentPath[^1]} ({u.CurrentPath.Count} cells)")));
        Assert.Empty(up);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_factory_turning_out_units_keeps_its_door_clear(bool rally)
    {
        // A 3×3 factory (door to the south) produces 12 units, one a second, while a unit drives up to the door against
        // the stream: everyone gets where they are going and nobody is left standing in the doorway.
        var tank = new UnitStats { MaxHp = 200, Cost = 10, BuildTicks = 20, Speed = Fix.FromRatio(15, 10) };
        var factoryStats = new UnitStats
        {
            MaxHp = 2000, Cost = 10, BuildTicks = 20, Speed = Fix.Zero, Structure = new StructureStats { Role = StructureRole.Factory },
        };
        var world = new SimWorld(new NavGrid(48, 48), seed: 3) { StatsResolver = b => b == "FACTORY" ? factoryStats : tank };
        world.SetMoney(1, 100_000);
        var footprint = Enumerable.Range(0, 9).Select(i => (20 + i % 3, 20 + i / 3)).ToList();
        var factory = world.SpawnStructure("FACTORY", 1, (21, 21), 16384, factoryStats, footprint);
        var door = world.ExitCell(factory);
        if (rally)
            world.Issue(new SetRallyPointCommand(1, factory.Id, 21, 36));
        for (var i = 0; i < 12; i++)
            world.Issue(new ProduceCommand(1, factory.Id, "TANK"));
        var visitor = world.SpawnUnit("TANK", 1, FixVec2.CellCenter(21, 40), stats: tank);
        world.Issue(new MoveCommand(1, [visitor.Id], door.X, door.Y));
        for (var tick = 0; tick < 60 * SimWorld.TicksPerSecond; tick++)
            world.Step();
        // The visitor got to the door; send it away again and let everything settle.
        Assert.True(System.Math.Abs(visitor.Position.Cell.X - door.X) <= 1 && System.Math.Abs(visitor.Position.Cell.Y - door.Y) <= 1,
            $"visitor at {visitor.Position.Cell}");
        world.Issue(new MoveCommand(1, [visitor.Id], 40, 40));
        var ticks = RunUntilIdle(world, 60 * SimWorld.TicksPerSecond);
        var units = world.Units.Where(u => !u.IsStructure).ToList();
        output.WriteLine($"settled after {ticks} more ticks; " + string.Join(", ", units.Select(u => $"{u.Id}:{u.Position.Cell}")));
        Assert.Equal(13, units.Count);
        Assert.All(units, u => Assert.False(u.IsMoving, $"unit {u.Id} still moving at {u.Position.Cell}"));
        Assert.DoesNotContain(units, u => u.Position.Cell == door);
    }

    [Fact]
    public void A_renewed_attack_move_does_not_break_off_the_fight()
    {
        // A tank attack-moving east meets an enemy building beside its way. Its owner (the computer player does this every
        // second) renews the attack-move: the tank must keep fighting the building instead of turning back towards the
        // goal each time and returning when it is out of range (the dance seen on Islands).
        var tank = new UnitStats
        {
            MaxHp = 500, Speed = Fix.FromRatio(15, 10),
            Weapons = [new WeaponStats { Id = "GUN", Range = Fix.FromInt(5), Damage = 20, ShootDelay = 10 }],
        };
        var world = new SimWorld(new NavGrid(48, 30), seed: 1);
        var attacker = world.SpawnUnit("TANK", 1, FixVec2.CellCenter(4, 10), stats: tank);
        var building = world.SpawnStructure("BUNKER", 2, (22, 16), 0, new UnitStats { MaxHp = 600, Speed = Fix.Zero, Structure = new StructureStats() },
            [(22, 16)]);
        var engagedTicks = 0;
        var brokenOff = 0;
        for (var tick = 0; tick < 90 * SimWorld.TicksPerSecond && building.IsAlive; tick++)
        {
            if (tick % SimWorld.TicksPerSecond == 0)
                world.Issue(new AttackMoveCommand(1, [attacker.Id], 44, 10));
            world.Step();
            if (attacker.AttackOrderTargetId == building.Id)
                engagedTicks++;
            else if (engagedTicks > 0 && building.IsAlive)
                brokenOff++;
        }

        output.WriteLine($"engaged {engagedTicks} ticks, broken off {brokenOff} ticks, building alive {building.IsAlive}");
        Assert.False(building.IsAlive);
        Assert.Equal(0, brokenOff);
    }

    [Fact]
    public void Units_do_not_take_on_enemies_they_cannot_get_within_range_of()
    {
        // A tank on the west bank of a river (x 20..23) sees an enemy building on the east bank, inside its notice range
        // but out of weapon range from every cell it can reach. It must not chase it (it would park on the bank with the
        // building as its target for ever, its guns locked on it), and must fight the enemy that then comes close.
        var nav = new NavGrid(40, 20);
        for (var y = 0; y < 20; y++)
        {
            for (var x = 20; x <= 23; x++)
            {
                nav.SetWater(x, y, true);
                nav.SetTerrainCost(x, y, NavGrid.Blocked);
            }
        }

        var tank = new UnitStats
        {
            MaxHp = 500, Speed = Fix.FromRatio(15, 10),
            Weapons = [new WeaponStats { Id = "GUN", Range = Fix.FromInt(5), Damage = 20, ShootDelay = 10 }],
        };
        var world = new SimWorld(nav, seed: 1);
        var guard = world.SpawnUnit("TANK", 1, FixVec2.CellCenter(16, 10), stats: tank);
        world.SpawnStructure("BUNKER", 2, (25, 10), 0, new UnitStats { MaxHp = 600, Speed = Fix.Zero, Structure = new StructureStats() }, [(25, 10)]);
        for (var tick = 0; tick < 10 * SimWorld.TicksPerSecond; tick++)
            world.Step();
        output.WriteLine($"guard {guard.Order} target {guard.AttackOrderTargetId} at {guard.Position.Cell}");
        Assert.Equal(0, guard.AttackOrderTargetId);

        var intruder = world.SpawnUnit("SCOUT", 2, FixVec2.CellCenter(guard.Position.Cell.X - 3, guard.Position.Cell.Y + 2), stats: new UnitStats { MaxHp = 400, Speed = Fix.Zero });
        for (var tick = 0; tick < 10 * SimWorld.TicksPerSecond; tick++)
            world.Step();
        output.WriteLine($"intruder hp {intruder.Hp}");
        Assert.True(intruder.Hp < 400, "the guard never fired at the enemy next to it");
    }

    [Fact]
    public void Aircraft_fly_straight_to_their_goal()
    {
        var world = new SimWorld(new NavGrid(64, 64), seed: 1);
        var heli = world.SpawnUnit("HELI", 1, FixVec2.CellCenter(2, 2), stats: new UnitStats { MaxHp = 100, Speed = Fix.FromInt(4), Movement = MovementClass.Air });
        world.Issue(new MoveCommand(1, [heli.Id], 60, 30));
        world.Step();
        output.WriteLine($"path {heli.CurrentPath.Count} cells");
        // Every point of the flight stays within a cell of the straight line from start to goal.
        var maxOff = Fix.Zero;
        var start = FixVec2.CellCenter(2, 2);
        var goal = FixVec2.CellCenter(60, 30);
        var line = goal - start;
        for (var tick = 0; tick < 60 * SimWorld.TicksPerSecond && heli.IsMoving; tick++)
        {
            world.Step();
            var p = heli.Position - start;
            var cross = Fix.Abs(p.X * line.Y - p.Y * line.X) / line.Length;
            maxOff = Fix.Max(maxOff, cross);
        }

        output.WriteLine($"max off the line {maxOff}");
        Assert.Equal((60, 30), heli.Position.Cell);
        Assert.True(maxOff < Fix.One, $"strayed {maxOff} cells off the straight line");
    }
}
