using System.Text.Json;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;
using Xunit;

namespace Earth2150.Simulation.Tests;

/// <summary>Aircraft in height bands (issue #36, SimWorld.Air; rules from Earth2150.exe 0x4B22F0, 0x4B3C20).</summary>
public class AirBandTests
{
    // 6 ticks a cell.
    private static readonly UnitStats Heli = new() { MaxHp = 100, Speed = Fix.FromRatio(20, 6), MoveDelay = 6, Movement = MovementClass.Air, TurnRate = 65536 };

    private static SimWorld World() => new(new NavGrid(64, 64), seed: 6) { StatsResolver = _ => Heli };

    private static Unit Spawn(SimWorld world, int x, int y) => world.SpawnUnit("HELI", 1, FixVec2.CellCenter(x, y), stats: Heli);

    private static int Mask(int band) => (band > 0 ? 1 << (band - 1) : 0) | 1 << band | (band < SimWorld.AirBandCount - 1 ? 1 << (band + 1) : 0);

    private static IEnumerable<(int X, int Y)> Cells(Unit u) => u.StepActive ? [u.StepFrom, u.StepTo] : [u.Position.Cell];

    /// <summary>No two aircraft hold overlapping bands above one cell.</summary>
    private static void AssertSeparated(SimWorld world)
    {
        var aircraft = world.Units.Where(u => u.IsAlive && u.Stats.Movement == MovementClass.Air).ToList();
        for (var i = 0; i < aircraft.Count; i++)
        {
            for (var j = i + 1; j < aircraft.Count; j++)
            {
                foreach (var cell in Cells(aircraft[i]).Intersect(Cells(aircraft[j])))
                {
                    int a = aircraft[i].AirBandAbove(cell), b = aircraft[j].AirBandAbove(cell);
                    Assert.True((Mask(a) & Mask(b)) == 0, $"tick {world.Tick}: {aircraft[i].Id} (band {a}) and {aircraft[j].Id} (band {b}) overlap above {cell}");
                }
            }
        }
    }

    [Fact]
    public void Five_aircraft_fit_above_one_cell_in_bands_one_four_seven_ten_and_thirteen()
    {
        var world = World();
        var fleet = Enumerable.Range(0, 5).Select(_ => Spawn(world, 20, 20)).ToList();
        world.Step();
        Assert.Equal(new[] { 1, 4, 7, 10, 13 }, fleet.Select(u => u.AirBand).OrderBy(b => b));
        AssertSeparated(world);
        Assert.All(fleet, u => Assert.Equal((20, 20), u.Position.Cell)); // nobody left the cell for it
    }

    [Fact]
    public void An_aircraft_flies_the_cells_of_the_straight_line_to_its_goal()
    {
        var world = World();
        var heli = Spawn(world, 2, 2);
        world.Issue(new MoveCommand(1, [heli.Id], 40, 15));
        world.Step();
        var path = heli.CurrentPath;
        Assert.Equal((40, 15), path[^1]);
        Assert.Equal(38, path.Count); // one cell per step along the long side
        for (var i = 1; i < path.Count; i++)
            Assert.True(System.Math.Abs(path[i].X - path[i - 1].X) <= 1 && System.Math.Abs(path[i].Y - path[i - 1].Y) <= 1);
        for (var tick = 0; tick < 60 * SimWorld.TicksPerSecond && heli.IsMoving; tick++)
            world.Step();
        Assert.Equal((40, 15), heli.Position.Cell);
    }

    [Fact]
    public void Aircraft_meeting_head_on_never_hold_the_same_bands_and_both_arrive()
    {
        var world = World();
        var east = Spawn(world, 4, 30);
        var west = Spawn(world, 40, 30);
        world.Issue(new MoveCommand(1, [east.Id], 40, 30));
        world.Issue(new MoveCommand(1, [west.Id], 4, 30));
        for (var tick = 0; tick < 60 * SimWorld.TicksPerSecond && world.Units.Any(u => u.IsMoving || tick < 2); tick++)
        {
            world.Step();
            AssertSeparated(world);
        }

        Assert.Equal((40, 30), east.Position.Cell);
        Assert.Equal((4, 30), west.Position.Cell);
    }

    [Fact]
    public void The_grid_shows_the_band_an_aircraft_climbs_or_sinks_to_on_the_spot()
    {
        // Meeting head on, the aircraft climb or sink on the spot to get past each other. The grid of bands has to show the new band
        // above the cell at once, or an aircraft after it in the same tick could take a band it holds.
        var world = World();
        var east = Spawn(world, 4, 30);
        var west = Spawn(world, 40, 30);
        world.Issue(new MoveCommand(1, [east.Id], 40, 30));
        world.Issue(new MoveCommand(1, [west.Id], 4, 30));
        var evaded = false;
        for (var tick = 0; tick < 60 * SimWorld.TicksPerSecond && world.Units.Any(u => u.IsMoving || tick < 2); tick++)
        {
            world.Step();
            evaded |= world.Units.Any(u => u.AirBand != SimWorld.CruiseBand);
            foreach (var aircraft in world.Units.Where(u => u.IsAlive && u.Stats.Movement == MovementClass.Air))
            {
                foreach (var cell in Cells(aircraft))
                {
                    var band = aircraft.AirBandAbove(cell);
                    Assert.True((world.AirBandsAt(cell.X, cell.Y) & Mask(band)) == Mask(band), $"tick {world.Tick}: band {band} of {aircraft.Id} not in the grid above {cell}");
                }
            }
        }

        Assert.True(evaded);
    }

    [Fact]
    public void An_aircraft_leaving_its_factory_holds_no_cell_on_the_ground()
    {
        var factoryStats = new UnitStats
        {
            MaxHp = 2000, Cost = 10, BuildTicks = 20, Speed = Fix.Zero,
            Structure = new StructureStats { Role = StructureRole.Factory, Footprint = FootprintShape.Rect(3, 3, 1, 1) },
        };
        var heliStats = new UnitStats { MaxHp = 100, Cost = 10, BuildTicks = 20, Speed = Fix.FromRatio(20, 6), MoveDelay = 6, Movement = MovementClass.Air };
        var world = new SimWorld(new NavGrid(40, 40), seed: 4) { StatsResolver = b => b == "FACTORY" ? factoryStats : heliStats };
        world.SetMoney(1, 1000);
        var factory = world.SpawnStructure("FACTORY", 1, (20, 20), 0, factoryStats);
        world.Issue(new ProduceCommand(1, factory.Id, "HELI"));
        Unit? heli = null;
        for (var i = 0; i < 120 && heli == null; i++)
        {
            world.Step();
            heli = world.Units.FirstOrDefault(u => u.TypeId == "HELI");
        }

        Assert.NotNull(heli);
        var (x, y) = heli.Position.Cell;
        Assert.NotEqual(heli.Id, world.UnitAt(SimWorld.SurfaceLayer, x, y)); // it held the door cell for the tick it came out
    }

    [Fact]
    public void A_hovering_aircraft_is_pushed_up_by_one_that_needs_its_bands_and_sinks_back_afterwards()
    {
        var world = World();
        var hovering = Spawn(world, 10, 20);
        var flier = Spawn(world, 4, 20);
        world.Issue(new MoveCommand(1, [flier.Id], 20, 20));
        var highest = hovering.AirBand;
        for (var tick = 0; tick < 30 * SimWorld.TicksPerSecond && flier.IsMoving || tick < 2; tick++)
        {
            world.Step();
            AssertSeparated(world);
            highest = System.Math.Max(highest, hovering.AirBand);
        }

        Assert.Equal((20, 20), flier.Position.Cell);
        Assert.True(highest > SimWorld.CruiseBand, $"the hovering aircraft was never pushed (highest band {highest})");
        for (var tick = 0; tick < 15 * SimWorld.TicksPerSecond; tick++)
            world.Step();
        Assert.Equal(SimWorld.CruiseBand, hovering.AirBand);
    }

    [Fact]
    public void A_hovering_aircraft_is_pushed_up_only_into_free_bands()
    {
        // Two aircraft hover over one cell in bands 4 and 7. Pushing the lower one up a band needs the upper one to go up first (the
        // original pushes the blocker up recursively, 0x4B3C20); no two ever hold the same band.
        var world = World();
        var low = Spawn(world, 10, 20);
        var high = Spawn(world, 10, 20);
        var flier = Spawn(world, 4, 20);
        world.Step();
        Assert.Equal((4, 7), (low.AirBand, high.AirBand));
        world.Issue(new MoveCommand(1, [flier.Id], 20, 20));
        for (var tick = 0; tick < 30 * SimWorld.TicksPerSecond && flier.IsMoving || tick < 2; tick++)
        {
            world.Step();
            AssertSeparated(world);
        }

        Assert.Equal((20, 20), flier.Position.Cell);
    }

    [Fact]
    public void An_aircraft_waiting_for_a_band_is_not_stopped_by_ground_units_below_its_way()
    {
        // Ending a way short of cells held by standing units is the ground units' rule: an aircraft flies over them and only waits
        // for the bands. The first aircraft leaves the cell the second needs, so there is nobody to push up while it steps.
        var world = World();
        var leaving = Spawn(world, 6, 5);
        var heli = Spawn(world, 5, 5);
        foreach (var x in new[] { 6, 7, 8 })
            world.SpawnUnit("POST", 1, FixVec2.CellCenter(x, 5), stats: new UnitStats { MaxHp = 100, Speed = Fix.Zero });
        world.Issue(new MoveCommand(1, [leaving.Id], 6, 40));
        world.Issue(new MoveCommand(1, [heli.Id], 8, 5));
        for (var tick = 0; tick < 10 * SimWorld.TicksPerSecond; tick++)
        {
            world.Step();
            AssertSeparated(world);
        }

        Assert.Equal((8, 5), heli.Position.Cell);
    }

    private static readonly UnitStats Depot = new()
    {
        MaxHp = 3000, Speed = Fix.Zero, Structure = new StructureStats { Role = StructureRole.None },
    };

    /// <summary>Land on x &lt; 30, a sea on x ≥ 30, a 3 × 3 building on (27..29, 19..21) at the shore (issue #62).</summary>
    private static SimWorld ShoreWorld()
    {
        var nav = new NavGrid(64, 64);
        for (var y = 0; y < 64; y++)
        {
            for (var x = 30; x < 64; x++)
            {
                nav.SetWater(x, y, true);
                nav.SetTerrainCost(x, y, NavGrid.Blocked);
            }
        }

        var world = new SimWorld(nav, seed: 6) { StatsResolver = _ => Heli };
        List<(int X, int Y)> footprint = [];
        for (var y = 19; y <= 21; y++)
        {
            for (var x = 27; x <= 29; x++)
                footprint.Add((x, y));
        }

        world.SpawnStructure("DEPOT", 1, (28, 20), 0, Depot, footprint);
        return world;
    }

    private static void FlyUntilIdle(SimWorld world, IReadOnlyList<Unit> fleet)
    {
        world.Step(); // the orders are carried out in the next tick
        for (var tick = 0; tick < 120 * SimWorld.TicksPerSecond && fleet.Any(u => u.IsMoving); tick++)
            world.Step();
    }

    [Fact]
    public void An_aircraft_ordered_over_water_or_onto_a_building_flies_there()
    {
        var world = ShoreWorld();
        var sea = Spawn(world, 10, 5);
        var roof = Spawn(world, 10, 40);
        world.Issue(new MoveCommand(1, [sea.Id], 40, 5));
        world.Issue(new MoveCommand(1, [roof.Id], 28, 20));
        FlyUntilIdle(world, [sea, roof]);
        Assert.Equal((40, 5), sea.Position.Cell); // not a land cell at x = 29
        Assert.Equal((28, 20), roof.Position.Cell); // not the nearest free ground beside the building
    }

    [Fact]
    public void A_group_of_aircraft_takes_one_cell_each_around_the_target_whatever_lies_under_them()
    {
        // The target is the first sea cell beside the building: the nine cells around it are land under the building and sea.
        var world = ShoreWorld();
        var fleet = Enumerable.Range(0, 9).Select(i => Spawn(world, 5, 2 + 3 * i)).ToList();
        world.Issue(new MoveCommand(1, fleet.Select(u => u.Id).ToList(), 30, 20));
        world.Step();
        var block = (from y in Enumerable.Range(19, 3) from x in Enumerable.Range(29, 3) select (x, y)).ToHashSet();
        Assert.True(block.SetEquals(fleet.Select(u => u.CurrentPath[^1])), "goals: " + string.Join(" ", fleet.Select(u => u.CurrentPath[^1])));
        FlyUntilIdle(world, fleet);
        Assert.True(block.SetEquals(fleet.Select(u => u.Position.Cell)), "at: " + string.Join(" ", fleet.Select(u => u.Position.Cell)));
    }

    [Fact]
    public void In_a_mixed_group_the_aircraft_take_the_cells_around_the_target_and_the_tanks_the_cells_they_would_get_alone()
    {
        var tank = new UnitStats { MaxHp = 100, Speed = Fix.FromRatio(20, 6), MoveDelay = 6, TurnRate = 65536 };
        List<(int X, int Y)> TankGoals(bool withAircraft)
        {
            var world = ShoreWorld();
            // The aircraft come first (lower ids), so they would take the ground cells first if they still shared them with the tanks.
            var fleet = withAircraft ? Enumerable.Range(0, 3).Select(i => Spawn(world, 5, 2 + 3 * i)).ToList() : [];
            var tanks = Enumerable.Range(0, 2).Select(i => world.SpawnUnit("TANK", 1, FixVec2.CellCenter(5, 30 + 3 * i), stats: tank)).ToList();
            world.Issue(new MoveCommand(1, fleet.Concat(tanks).Select(u => u.Id).ToList(), 30, 20));
            world.Step();
            if (withAircraft) // the target and the first cells of its ring, row by row
                Assert.Equal(new[] { (30, 20), (29, 19), (30, 19) }.ToHashSet(), fleet.Select(u => u.CurrentPath[^1]).ToHashSet());
            return tanks.Select(t => t.CurrentPath[^1]).ToList();
        }

        Assert.Equal(TankGoals(withAircraft: false), TankGoals(withAircraft: true));
    }

    [Fact]
    public void An_aircraft_patrols_to_a_point_over_the_sea()
    {
        var world = ShoreWorld();
        var heli = Spawn(world, 10, 5);
        world.Issue(new PatrolCommand(1, [heli.Id], 40, 5));
        world.Step();
        Assert.Equal((40, 5), heli.Behaviour.PatrolB); // not a land cell at x = 29
    }

    [Fact]
    public void An_aircraft_attack_moves_to_a_point_over_the_sea()
    {
        var world = ShoreWorld();
        var heli = Spawn(world, 10, 5);
        world.Issue(new AttackMoveCommand(1, [heli.Id], 40, 5));
        world.Step();
        Assert.Equal((40, 5), heli.CurrentPath[^1]);
    }

    [Fact]
    public void A_queued_order_sends_an_aircraft_on_to_a_point_over_the_sea()
    {
        var world = ShoreWorld();
        var heli = Spawn(world, 10, 5);
        world.Issue(new MoveCommand(1, [heli.Id], 15, 5));
        world.Issue(new MoveCommand(1, [heli.Id], 40, 5, Queue: OrderQueue.Append));
        for (var tick = 0; tick < 120 * SimWorld.TicksPerSecond && heli.Position.Cell != (40, 5); tick++)
            world.Step();
        Assert.Equal((40, 5), heli.Position.Cell);
    }

    [Fact]
    public void A_computer_players_aircraft_without_ammunition_retreats_to_a_point_over_the_sea()
    {
        // A computer player's unit with only empty ammunition weapons flees from the nearest enemy, to the point as far
        // beyond it as the enemy is before it: (27, 5) away from (23, 5) is (31, 5), the second sea cell.
        var world = ShoreWorld();
        world.SetComputerPlayer(2);
        var gun = new WeaponStats { Id = "GUN", Range = Fix.FromInt(6), Damage = 20, ShootDelay = 10, NeedsSupply = true, MagazineSize = 2, AmmoType = 4 };
        var heli = world.SpawnUnit("HELI", 2, FixVec2.CellCenter(27, 5), stats: new UnitStats
        {
            MaxHp = 100, Speed = Fix.FromRatio(20, 6), MoveDelay = 6, Movement = MovementClass.Air, TurnRate = 65536, SightRadius = 8, Weapons = [gun],
        });
        world.ScriptSetAmmo(heli.Id, 0);
        var flak = new WeaponStats { Id = "FLAK", Range = Fix.FromInt(6), Damage = 5, ShootDelay = 10, CanTargetAir = true };
        world.SpawnUnit("TANK", 1, FixVec2.CellCenter(23, 5), stats: new UnitStats { MaxHp = 1000, SightRadius = 8, Weapons = [flak] });
        for (var tick = 0; tick < 10 * SimWorld.TicksPerSecond && heli.Order != UnitOrder.Retreat; tick++)
            world.Step();
        Assert.Equal(UnitOrder.Retreat, heli.Order);
        Assert.Equal((31, 5), heli.CurrentPath[^1]); // not the nearest land cell at x = 29
    }

    /// <summary>
    /// A two-cell building at (20, 10) and (21, 10) facing east whose second cell takes <paramref name="clearance"/> bands from the
    /// ground up and its first none (LC's solar plant: 4).
    /// </summary>
    private static UnitStats Tall(int clearance) => new()
    {
        MaxHp = 1000, Speed = Fix.Zero,
        Structure = new StructureStats
        {
            Role = StructureRole.None,
            Footprint = new FootprintShape([[(0, 0), (0, -1)], [(0, 0), (1, 0)], [(0, 0), (0, 1)], [(0, 0), (-1, 0)]],
                [[0, 0], [0, 0], [0, 0], [0, 0]],
                [[0, (byte)clearance], [0, (byte)clearance], [0, (byte)clearance], [0, (byte)clearance]]),
        },
    };

    [Theory]
    [InlineData(3, 4)]
    [InlineData(4, 5)]
    [InlineData(6, 7)]
    public void An_aircraft_ordered_onto_a_tall_building_hovers_above_its_top(int clearance, int band)
    {
        var world = World();
        world.SpawnStructure("SOLAR", 1, (20, 10), 0, Tall(clearance));
        var heli = Spawn(world, 10, 10);
        world.Issue(new MoveCommand(1, [heli.Id], 21, 10));
        FlyUntilIdle(world, [heli]);
        Assert.Equal((21, 10), heli.Position.Cell);
        Assert.Equal(clearance, world.ClearanceAt(21, 10));
        Assert.Equal(0, world.ClearanceAt(20, 10));
        for (var tick = 0; tick < 5 * SimWorld.TicksPerSecond; tick++)
            world.Step();
        Assert.Equal(band, heli.AirBand); // the lowest band whose lower neighbour is above the top; it does not sink back into it
    }

    [Fact]
    public void An_aircraft_crossing_a_tall_building_flies_above_it_and_sinks_back_to_the_cruising_band()
    {
        var world = World();
        world.SpawnStructure("SOLAR", 1, (20, 10), 0, Tall(4));
        var heli = Spawn(world, 10, 10);
        world.Issue(new MoveCommand(1, [heli.Id], 30, 10));
        world.Step();
        var over = false;
        for (var tick = 0; tick < 60 * SimWorld.TicksPerSecond && heli.IsMoving; tick++)
        {
            world.Step();
            foreach (var cell in Cells(heli))
            {
                if (cell != (21, 10))
                    continue;
                over = true;
                Assert.True((Mask(heli.AirBandAbove(cell)) & 0b1111) == 0, $"tick {world.Tick}: band {heli.AirBandAbove(cell)} over the building's top");
            }
        }

        Assert.True(over);
        Assert.Equal((30, 10), heli.Position.Cell);
        for (var tick = 0; tick < 3 * SimWorld.TicksPerSecond; tick++)
            world.Step();
        Assert.Equal(SimWorld.CruiseBand, heli.AirBand);
    }

    [Fact]
    public void A_building_rising_under_a_hovering_aircraft_lifts_it_and_its_end_lets_it_sink_back()
    {
        var world = World();
        var heli = Spawn(world, 21, 10);
        world.Step();
        Assert.Equal(SimWorld.CruiseBand, heli.AirBand);
        var solar = world.SpawnStructure("SOLAR", 1, (20, 10), 0, Tall(4));
        world.Step();
        Assert.Equal(5, heli.AirBand);
        world.ScriptKillUnit(solar.Id);
        for (var tick = 0; tick < 3 * SimWorld.TicksPerSecond; tick++)
            world.Step();
        Assert.Equal(0, world.ClearanceAt(21, 10));
        Assert.Equal(SimWorld.CruiseBand, heli.AirBand);
    }

    [Fact]
    public void The_bands_are_kept_by_a_snapshot()
    {
        var a = World();
        var fleet = Enumerable.Range(0, 3).Select(_ => Spawn(a, 20, 20)).ToList();
        a.Issue(new MoveCommand(1, [fleet[0].Id], 30, 25));
        for (var i = 0; i < 25; i++)
            a.Step();
        var json = JsonSerializer.Serialize(a.CaptureSnapshot());
        var b = World();
        foreach (var _ in fleet)
            Spawn(b, 1, 1);
        b.ApplySnapshot(JsonSerializer.Deserialize<WorldSnapshot>(json)!);
        Assert.Equal(a.Units.Select(u => u.AirBand), b.Units.Select(u => u.AirBand));
        Assert.Equal(a.StateHash(), b.StateHash());
        for (var i = 0; i < 200; i++)
        {
            a.Step();
            b.Step();
            Assert.Equal(a.StateHash(), b.StateHash());
        }
    }
}
