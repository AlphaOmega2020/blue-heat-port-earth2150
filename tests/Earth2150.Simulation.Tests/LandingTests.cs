using System.Text.Json;
using Earth2150.Simulation.Combat;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;
using Xunit;

namespace Earth2150.Simulation.Tests;

/// <summary>Aircraft landing and taking off (issue #6, SimWorld.Landing; rules from Earth2150.exe 0x4B1B70, 0x4AD420, 0x4A8A40).</summary>
public class LandingTests
{
    private static readonly WeaponStats Rockets = new() { Id = "ROCKETS", Range = Fix.FromInt(6), Damage = 10, CanTargetAir = true };
    // 6 ticks a cell: a band step takes 5 ticks (3/4), the touchdown 3 (3/8).
    private static readonly UnitStats Heli = new()
    {
        MaxHp = 100, Speed = Fix.FromRatio(20, 6), MoveDelay = 6, Movement = MovementClass.Air, TurnRate = 65536, SightRadius = 10, Weapons = [Rockets],
    };
    private static readonly UnitStats Tank = new() { MaxHp = 100, Speed = Fix.FromRatio(20, 12), MoveDelay = 12, TurnRate = 65536 };

    private static SimWorld World(NavGrid? nav = null) => new(nav ?? new NavGrid(64, 64), seed: 6) { StatsResolver = _ => Heli };

    private static Unit SpawnHeli(SimWorld world, int x, int y, UnitStats? stats = null) =>
        world.SpawnUnit("HELI", 1, FixVec2.CellCenter(x, y), stats: stats ?? Heli);

    private static void Run(SimWorld world, int ticks)
    {
        for (var i = 0; i < ticks; i++)
            world.Step();
    }

    [Fact]
    public void Landen_sinks_band_by_band_and_holds_the_cell_like_a_ground_unit()
    {
        var world = World();
        var heli = SpawnHeli(world, 20, 20);
        world.Step();
        Assert.Equal(SimWorld.CruiseBand, heli.AirBand);
        world.Issue(new LandCommand(1, [heli.Id]));
        var bands = new List<int>();
        for (var i = 0; i < 60 && !heli.IsGrounded; i++)
        {
            world.Step();
            if (bands.Count == 0 || bands[^1] != heli.AirBand)
                bands.Add(heli.AirBand);
        }

        Assert.True(heli.IsGrounded, $"phase {heli.AirPhase}, band {heli.AirBand}");
        Assert.Equal(new[] { 3, 2, 1, 0 }, bands.Where(b => b < SimWorld.CruiseBand));
        Assert.False(heli.IsAirborne);
        Assert.Equal(heli.Id, world.UnitAt(SimWorld.SurfaceLayer, 20, 20));
        Assert.Equal(0, world.AirBandsAt(20, 20)); // it left the bands
        Assert.Equal((20, 20), heli.Position.Cell);
    }

    [Fact]
    public void A_landing_over_water_or_a_building_is_refused_and_the_aircraft_stays_low()
    {
        var nav = new NavGrid(64, 64);
        nav.SetClass(20, 20, NavGrid.ClassWater);
        nav.Occupy(30, 30, true);
        var world = World(nav);
        var overWater = SpawnHeli(world, 20, 20);
        var overBuilding = SpawnHeli(world, 30, 30);
        world.Issue(new LandCommand(1, [overWater.Id, overBuilding.Id]));
        Run(world, 10 * SimWorld.TicksPerSecond);
        foreach (var heli in new[] { overWater, overBuilding })
        {
            Assert.Equal(AirPhase.Low, heli.AirPhase);
            Assert.Equal(0, heli.AirBand); // it does not climb back to cruise
            Assert.True(heli.IsAirborne);
            Assert.Equal(0, world.UnitAt(SimWorld.SurfaceLayer, heli.Position.Cell.X, heli.Position.Cell.Y));
        }
    }

    [Fact]
    public void A_landing_over_a_teleporters_pad_or_a_finished_tunnel_entrance_is_refused()
    {
        // The grid keeps both cells passable for units, yet they are buildings: a landed aircraft there could not be pushed away.
        var world = World();
        var teleporter = new UnitStats
        {
            MaxHp = 1500, Speed = Fix.Zero,
            Structure = new StructureStats { Role = StructureRole.Teleporter, Entry = (1, 1), Exit = (2, 1) },
        };
        var entrance = new UnitStats { MaxHp = 750, Speed = Fix.Zero, Structure = new StructureStats { Role = StructureRole.TunnelEntrance } };
        // The footprint leaves the pad (1, 1) out, as the game's footprints do: units drive onto it.
        world.SpawnStructure("UCSBTE", 1, (30, 30), 0, teleporter, [(30, 30), (31, 30), (30, 31), (30, 32), (31, 32)]);
        world.SpawnStructure("EDBEN1", 1, (40, 40), 0, entrance, []); // own: an enemy one would draw the aircraft into a fight
        var pad = world.TeleporterPad(world.Units.First(u => u.Stats == teleporter));
        Assert.Equal((31, 31), pad);
        Assert.True(world.Nav.IsPassable(pad.X, pad.Y));
        Assert.True(world.Nav.IsPassable(40, 40));
        var overPad = SpawnHeli(world, pad.X, pad.Y);
        var overEntrance = SpawnHeli(world, 40, 40);
        world.Issue(new LandCommand(1, [overPad.Id, overEntrance.Id]));
        Run(world, 10 * SimWorld.TicksPerSecond);
        foreach (var heli in new[] { overPad, overEntrance })
        {
            Assert.Equal(AirPhase.Low, heli.AirPhase);
            Assert.Equal(0, heli.AirBand);
            Assert.Equal(0, world.UnitAt(SimWorld.SurfaceLayer, heli.Position.Cell.X, heli.Position.Cell.Y));
        }
    }

    [Fact]
    public void A_landing_over_a_tall_buildings_top_settles_low_at_the_lowest_band_above_it_without_bobbing()
    {
        var world = World();
        var tall = new UnitStats
        {
            MaxHp = 1000, Speed = Fix.Zero,
            Structure = new StructureStats
            {
                Role = StructureRole.None,
                // Two cells east of the anchor; the second takes two bands from the ground up.
                Footprint = new FootprintShape([[(0, 0), (0, -1)], [(0, 0), (1, 0)], [(0, 0), (0, 1)], [(0, 0), (-1, 0)]],
                    [[0, 0], [0, 0], [0, 0], [0, 0]], [[0, 2], [0, 2], [0, 2], [0, 2]]),
            },
        };
        world.SpawnStructure("SOLAR", 1, (30, 30), 0, tall);
        var heli = SpawnHeli(world, 31, 30);
        world.Step(); // the building's clearance is stamped with the tick
        Assert.Equal(2, world.ClearanceAt(31, 30));
        Assert.Equal(SimWorld.CruiseBand, heli.AirBand);
        world.Issue(new LandCommand(1, [heli.Id]));
        Run(world, 10 * SimWorld.TicksPerSecond);

        Assert.Equal(AirPhase.Low, heli.AirPhase);
        Assert.Equal(3, heli.AirBand); // the lowest band above the top; the band below is inside it
        Assert.True(heli.IsAirborne);
        Assert.Equal(0, world.UnitAt(SimWorld.SurfaceLayer, 31, 30)); // no ground cell on a building
        for (var i = 0; i < 5 * SimWorld.TicksPerSecond; i++)
        {
            world.Step();
            Assert.Equal(3, heli.AirBand); // stable: it does not sink into the building and get lifted out again
            Assert.Equal(AirPhase.Low, heli.AirPhase);
        }
    }

    [Fact]
    public void A_standing_unit_is_pushed_aside_and_one_that_cannot_move_is_waited_for()
    {
        var world = World();
        var tank = world.SpawnUnit("TANK", 1, FixVec2.CellCenter(20, 20), stats: Tank);
        var wall = world.SpawnUnit("POST", 1, FixVec2.CellCenter(30, 30), stats: new UnitStats { MaxHp = 100, Speed = Fix.Zero });
        var pushing = SpawnHeli(world, 20, 20);
        var waiting = SpawnHeli(world, 30, 30);
        world.Issue(new LandCommand(1, [pushing.Id, waiting.Id]));
        Run(world, 15 * SimWorld.TicksPerSecond);

        Assert.True(pushing.IsGrounded);
        Assert.NotEqual((20, 20), tank.Position.Cell);
        Assert.Equal(AirPhase.Descending, waiting.AirPhase); // still trying, at band 0
        Assert.Equal(0, waiting.AirBand);

        world.ScriptKillUnit(wall.Id);
        Run(world, 2 * SimWorld.TicksPerSecond);
        Assert.True(waiting.IsGrounded);
    }

    [Fact]
    public void A_move_order_spins_the_rotor_up_climbs_to_the_cruising_band_and_flies()
    {
        var world = World();
        var heli = SpawnHeli(world, 20, 20);
        world.Issue(new LandCommand(1, [heli.Id]));
        Run(world, 3 * SimWorld.TicksPerSecond);
        Assert.True(heli.IsGrounded);

        world.Issue(new MoveCommand(1, [heli.Id], 30, 20));
        Run(world, 21); // the rotor needs 22 ticks
        Assert.Equal(AirPhase.SpinningUp, heli.AirPhase);
        Assert.Equal(heli.Id, world.UnitAt(SimWorld.SurfaceLayer, 20, 20));
        Run(world, 2);
        Assert.Equal(AirPhase.Climbing, heli.AirPhase);
        Assert.Equal(heli.Id, world.UnitAt(SimWorld.SurfaceLayer, 20, 20)); // the ground cell is held through band 0 (simulation.md)
        Assert.Equal(0, heli.AirBand);
        Assert.Equal((20, 20), heli.Position.Cell); // it climbs on the spot first

        Run(world, 6); // the first band step is 5 ticks, taken on the tick after the timer ran out
        Assert.Equal(1, heli.AirBand);
        Assert.Equal(0, world.UnitAt(SimWorld.SurfaceLayer, 20, 20)); // the vertical segment is over: the ground cell is free

        Run(world, 30 * SimWorld.TicksPerSecond);
        Assert.Equal(AirPhase.Flying, heli.AirPhase);
        Assert.Equal((30, 20), heli.Position.Cell);
        Assert.Equal(SimWorld.CruiseBand, heli.AirBand);
    }

    [Fact]
    public void An_aircraft_climbing_at_band_0_finishes_the_climb_when_an_enemy_is_in_range()
    {
        var world = World();
        var heli = SpawnHeli(world, 20, 20);
        world.Issue(new LandCommand(1, [heli.Id]));
        Run(world, 3 * SimWorld.TicksPerSecond);
        Assert.True(heli.IsGrounded);
        world.Issue(new MoveCommand(1, [heli.Id], 30, 20));
        Run(world, 23);
        Assert.Equal(AirPhase.Climbing, heli.AirPhase);
        Assert.Equal(0, heli.AirBand);

        var tank = world.SpawnUnit("TANK", 2, FixVec2.CellCenter(23, 20), stats: new UnitStats { MaxHp = 100000, Speed = Fix.Zero }); // in range (6)
        world.Issue(new AttackCommand(1, [heli.Id], tank.Id));
        Run(world, 3 * SimWorld.TicksPerSecond);
        Assert.Equal(UnitOrder.Attack, heli.Order);
        Assert.True(heli.AirBand > 0, $"band {heli.AirBand}, phase {heli.AirPhase}"); // the climb went on
        Assert.Equal(0, world.UnitAt(SimWorld.SurfaceLayer, 20, 20)); // the ground cell is free
        Assert.Equal(AirPhase.Flying, heli.AirPhase);
    }

    [Fact]
    public void An_aircraft_hovering_low_above_a_landed_one_is_pushed_up_when_that_one_takes_off_and_lands_after_it()
    {
        // B sinks to band 0 above landed A (a landed aircraft is not in the bands) and waits for the ground cell; A cannot be pushed.
        // A's take-off pushes B up instead of waiting for it forever.
        var world = World();
        var a = SpawnHeli(world, 20, 20);
        world.Issue(new LandCommand(1, [a.Id]));
        Run(world, 3 * SimWorld.TicksPerSecond);
        Assert.True(a.IsGrounded);
        var b = SpawnHeli(world, 20, 20);
        world.Issue(new LandCommand(1, [b.Id]));
        Run(world, 5 * SimWorld.TicksPerSecond);
        Assert.Equal(AirPhase.Descending, b.AirPhase); // waits at band 0 for the cell A holds
        Assert.Equal(0, b.AirBand);

        world.Issue(new MoveCommand(1, [a.Id], 30, 20));
        Run(world, 30 * SimWorld.TicksPerSecond);
        Assert.Equal((30, 20), a.Position.Cell);
        Assert.False(a.IsGrounded);
        Assert.True(b.IsGrounded, $"B: phase {b.AirPhase}, band {b.AirBand}");
        Assert.Equal(b.Id, world.UnitAt(SimWorld.SurfaceLayer, 20, 20));
    }

    [Fact]
    public void Stop_keeps_a_landed_aircraft_on_the_ground()
    {
        var world = World();
        var heli = SpawnHeli(world, 20, 20);
        world.Issue(new LandCommand(1, [heli.Id]));
        Run(world, 3 * SimWorld.TicksPerSecond);
        world.Issue(new MoveCommand(1, [heli.Id], 30, 20));
        Run(world, 5);
        world.Issue(new StopCommand(1, [heli.Id]));
        Run(world, 3 * SimWorld.TicksPerSecond);
        Assert.Equal(AirPhase.Grounded, heli.AirPhase);
        Assert.Equal(heli.Id, world.UnitAt(SimWorld.SurfaceLayer, 20, 20));
    }

    [Fact]
    public void A_move_to_its_own_cell_leaves_a_landed_aircraft_idle_and_on_the_ground()
    {
        var world = World();
        var heli = SpawnHeli(world, 20, 20);
        world.Issue(new LandCommand(1, [heli.Id]));
        Run(world, 3 * SimWorld.TicksPerSecond);
        Assert.True(heli.IsGrounded);

        world.Issue(new MoveCommand(1, [heli.Id], 20, 20));
        Run(world, 3);
        Assert.Equal(UnitOrder.Idle, heli.Order);
        Assert.Equal(AirPhase.Grounded, heli.AirPhase);
        Assert.Equal(heli.Id, world.UnitAt(SimWorld.SurfaceLayer, 20, 20));
    }

    [Fact]
    public void A_landed_aircraft_is_a_ground_target()
    {
        // The aircraft does not see the tank (sight 2), so it does not take off to attack it.
        var gun = new WeaponStats { Id = "GUN", Range = Fix.FromInt(6), Damage = 10, ShootDelay = 10 };
        var world = World();
        var heli = SpawnHeli(world, 20, 20, new UnitStats
        {
            MaxHp = 100, Speed = Fix.FromRatio(20, 6), MoveDelay = 6, Movement = MovementClass.Air, TurnRate = 65536, SightRadius = 2, Weapons = [Rockets],
        });
        var tank = world.SpawnUnit("TANK", 2, FixVec2.CellCenter(25, 20), stats: new UnitStats
        {
            MaxHp = 100, Speed = Fix.Zero, TurnRate = 65536, SightRadius = 10, Weapons = [gun],
        });
        world.Issue(new AttackCommand(2, [tank.Id], heli.Id));
        Run(world, 2 * SimWorld.TicksPerSecond);
        Assert.Equal(heli.Stats.MaxHp, heli.Hp); // no anti-air weapon: nothing hits it in the air

        world.Issue(new LandCommand(1, [heli.Id]));
        Run(world, 3 * SimWorld.TicksPerSecond);
        Assert.True(heli.IsGrounded);
        world.Issue(new AttackCommand(2, [tank.Id], heli.Id));
        Run(world, 3 * SimWorld.TicksPerSecond);
        Assert.True(heli.Hp < heli.Stats.MaxHp, $"hp {heli.Hp}");
    }

    [Fact]
    public void An_aircraft_that_takes_on_an_enemy_gives_its_landing_up()
    {
        var world = World();
        var heli = SpawnHeli(world, 20, 20);
        world.Issue(new LandCommand(1, [heli.Id]));
        Run(world, 3);
        world.SpawnUnit("TANK", 2, FixVec2.CellCenter(23, 20), stats: new UnitStats { MaxHp = 100000, Speed = Fix.Zero });
        Run(world, 3 * SimWorld.TicksPerSecond);
        Assert.Equal(UnitOrder.Attack, heli.Order);
        Assert.Equal(AirPhase.Flying, heli.AirPhase);
        Assert.True(heli.IsAirborne);
    }

    [Fact]
    public void A_landed_aircraft_handed_to_another_player_by_a_script_stays_landed()
    {
        var world = World();
        var heli = SpawnHeli(world, 20, 20);
        world.Issue(new LandCommand(1, [heli.Id]));
        Run(world, 3 * SimWorld.TicksPerSecond);
        Assert.True(heli.IsGrounded);

        var given = world.ScriptTransferUnit(heli.Id, 2)!;
        Assert.Equal(2, given.Owner);
        Assert.Equal(AirPhase.Grounded, given.AirPhase);
        Run(world, 2 * SimWorld.TicksPerSecond);
        Assert.Equal(AirPhase.Grounded, given.AirPhase);
        Assert.False(given.IsAirborne);
        Assert.Equal(given.Id, world.UnitAt(SimWorld.SurfaceLayer, 20, 20));
    }

    [Fact]
    public void Units_that_cannot_land_ignore_the_order()
    {
        var world = World();
        var carrier = SpawnHeli(world, 20, 20, new UnitStats { MaxHp = 100, Speed = Fix.FromRatio(20, 6), MoveDelay = 6, Movement = MovementClass.Air, TurnRate = 65536 });
        world.Issue(new LandCommand(1, [carrier.Id]));
        Run(world, 3 * SimWorld.TicksPerSecond);
        Assert.Equal(AirPhase.Flying, carrier.AirPhase);
        Assert.Equal(SimWorld.CruiseBand, carrier.AirBand);
    }

    [Fact]
    public void Landing_and_take_off_survive_a_snapshot_tick_for_tick()
    {
        foreach (var at in new[] { 7, 40, 70 }) // descending, grounded, spinning up
        {
            var a = World();
            var heli = SpawnHeli(a, 20, 20);
            SpawnHeli(a, 24, 20);
            a.Issue(new LandCommand(1, [heli.Id]));
            for (var i = 0; i < at; i++)
            {
                if (i == 55)
                    a.Issue(new MoveCommand(1, [heli.Id], 30, 20));
                a.Step();
            }

            var json = JsonSerializer.Serialize(a.CaptureSnapshot());
            var b = World();
            SpawnHeli(b, 1, 1);
            SpawnHeli(b, 2, 1);
            b.ApplySnapshot(JsonSerializer.Deserialize<WorldSnapshot>(json)!);
            Assert.Equal(a.Units.Select(u => u.AirPhase), b.Units.Select(u => u.AirPhase));
            Assert.Equal(a.StateHash(), b.StateHash());
            for (var i = 0; i < 300; i++)
            {
                a.Step();
                b.Step();
                Assert.Equal(a.StateHash(), b.StateHash());
            }
        }
    }
}
