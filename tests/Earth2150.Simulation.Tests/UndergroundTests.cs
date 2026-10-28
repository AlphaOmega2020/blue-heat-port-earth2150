using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;
using Xunit;

namespace Earth2150.Simulation.Tests;

public class UndergroundTests
{
    private static readonly UnitStats Entrance = new() { MaxHp = 750, Structure = new StructureStats { Role = StructureRole.TunnelEntrance } };

    private static UnitStats Tank(int sight = 8, params WeaponStats[] weapons) =>
        new() { MaxHp = 300, SightRadius = sight, Speed = Fix.FromInt(3), Weapons = weapons };

    private static WeaponStats Gun() => new() { Id = "GUN", Range = Fix.FromInt(5), Damage = 40, ShootDelay = 10 };

    /// <summary>
    /// 40x40 surface split by an impassable wall at x = 20; underground a corridor along y = 20 from x = 6 to 34 with a
    /// 3x3 room at each end.
    /// </summary>
    private static (NavGrid Surface, NavGrid Underground) Grids()
    {
        var surface = new NavGrid(40, 40);
        for (var y = 0; y < 40; y++)
            surface.SetTerrainCost(20, y, NavGrid.Blocked);

        var underground = new NavGrid(40, 40, NavGrid.Blocked);
        for (var x = 6; x <= 34; x++)
            underground.SetTerrainCost(x, 20, NavGrid.Normal);
        foreach (var cx in new[] { 6, 34 })
        {
            for (var dy = -1; dy <= 1; dy++)
            {
                for (var dx = -1; dx <= 1; dx++)
                    underground.SetTerrainCost(cx + dx, 20 + dy, NavGrid.Normal);
            }
        }

        return (surface, underground);
    }

    /// <summary>A world with the grids above and entrance pairs (surface + underground) at (6, 20) and (34, 20).</summary>
    private static SimWorld World(bool entrances = true)
    {
        var (surface, underground) = Grids();
        var world = new SimWorld(surface, seed: 7);
        world.SetUnderground(underground);
        if (entrances)
        {
            foreach (var x in new[] { 6, 34 })
            {
                world.SpawnStructure("EDBEN1", 1, (x, 20), 0, Entrance, []);
                world.SpawnStructure("EDBEN2", 1, (x, 20), 0, Entrance, [], SimWorld.UndergroundLayer);
            }
        }

        return world;
    }

    private static void Run(SimWorld world, int ticks, List<SimEvent>? log = null)
    {
        for (var i = 0; i < ticks; i++)
        {
            world.Step();
            log?.AddRange(world.Events);
        }
    }

    [Fact]
    public void A_lift_starts_only_when_the_cell_at_the_other_end_is_free()
    {
        var world = World();
        var tank = world.SpawnUnit("TANK", 1, FixVec2.CellCenter(4, 20), stats: Tank());
        // Something that cannot move stands on the underground end of the lift.
        var post = world.SpawnUnit("POST", 1, FixVec2.CellCenter(6, 20), stats: new UnitStats { MaxHp = 100, Speed = Fix.Zero }, layer: SimWorld.UndergroundLayer);
        world.Issue(new MoveCommand(1, [tank.Id], 9, 20, SimWorld.UndergroundLayer));
        Run(world, 5 * SimWorld.TicksPerSecond);
        Assert.Equal(SimWorld.SurfaceLayer, tank.Layer);
        Assert.Equal(0, tank.LiftTicks);

        world.ScriptKillUnit(post.Id);
        world.Issue(new MoveCommand(1, [tank.Id], 9, 20, SimWorld.UndergroundLayer));
        Run(world, 15 * SimWorld.TicksPerSecond);
        Assert.Equal(SimWorld.UndergroundLayer, tank.Layer);
        Assert.Equal((9, 20), tank.Position.Cell);
    }

    [Fact]
    public void A_unit_waiting_at_a_lift_gives_its_order_up_after_the_usual_wait()
    {
        // The wait for the other end counts once a tick, like any wait for a cell (SimWorld.Cells.WaitForCell, 100 ticks).
        var world = World();
        var tank = world.SpawnUnit("TANK", 1, FixVec2.CellCenter(4, 20), stats: Tank());
        world.SpawnUnit("POST", 1, FixVec2.CellCenter(6, 20), stats: new UnitStats { MaxHp = 100, Speed = Fix.Zero }, layer: SimWorld.UndergroundLayer);
        world.Issue(new MoveCommand(1, [tank.Id], 9, 20, SimWorld.UndergroundLayer));
        world.Step();
        long? arrived = null;
        for (var i = 0; i < 20 * SimWorld.TicksPerSecond && tank.IsMoving; i++)
        {
            world.Step();
            if (arrived == null && !tank.StepActive && tank.Position.Cell == (6, 20))
                arrived = world.Tick;
        }

        Assert.NotNull(arrived);
        Assert.False(tank.IsMoving);
        Assert.Equal(SimWorld.SurfaceLayer, tank.Layer);
        Assert.InRange(world.Tick - arrived.Value, 99, 101);
    }

    [Fact]
    public void A_unit_holds_the_other_end_of_the_lift_from_the_tick_it_drives_on()
    {
        // Held only from the next tick on, the underground end was open for that tick to a unit down there stepping onto it.
        var world = World();
        var tank = world.SpawnUnit("TANK", 1, FixVec2.CellCenter(4, 20), stats: Tank());
        world.Issue(new MoveCommand(1, [tank.Id], 9, 20, SimWorld.UndergroundLayer));
        for (var i = 0; i < 10 * SimWorld.TicksPerSecond && tank.LiftTicks == 0; i++)
            world.Step();

        Assert.True(tank.LiftTicks > 0);
        Assert.Equal(SimWorld.SurfaceLayer, tank.Layer);
        Assert.Equal(tank.Id, world.UnitAt(SimWorld.UndergroundLayer, 6, 20));
        Assert.Equal(tank.Id, world.UnitAt(SimWorld.SurfaceLayer, 6, 20));
    }

    [Fact]
    public void Layered_path_crosses_through_entrances()
    {
        var (surface, underground) = Grids();
        var finder = new LayeredPathfinder(surface, underground);
        var entrances = new HashSet<int> { 20 * 40 + 6, 20 * 40 + 34 };

        var path = finder.FindPath((2, 20), 0, (38, 20), 0, MovementClass.Ground, entrances);

        Assert.Equal((38, 20, 0), path[^1]);
        // Down at (6, 20), through the tunnel, up at (34, 20): each change is the same cell twice.
        var down = path.FindIndex(s => s == (6, 20, 1));
        var up = path.FindIndex(s => s == (34, 20, 0));
        Assert.True(down > 0 && path[down - 1] == (6, 20, 0));
        Assert.True(up > down && path[up - 1] == (34, 20, 1));
        Assert.All(path.Where(s => s.Layer == 1), s => Assert.True(underground.IsPassable(s.X, s.Y)));
        Assert.DoesNotContain(path, s => s.X == 20 && s.Layer == 0);

        // Air units never use tunnels; without entrances the goal is out of reach.
        Assert.NotEqual((38, 20, 0), finder.FindPath((2, 20), 0, (38, 20), 0, MovementClass.Ground, new HashSet<int>()).LastOrDefault());
        Assert.DoesNotContain(finder.FindPath((2, 20), 0, (5, 10), 0, MovementClass.Air, entrances), s => s.Layer == 1);
    }

    [Fact]
    public void Units_ride_the_lift_down_and_follow_the_tunnel()
    {
        var world = World();
        var tank = world.SpawnUnit("TANK", 1, FixVec2.CellCenter(3, 18), stats: Tank());
        var log = new List<SimEvent>();

        world.Issue(new MoveCommand(1, [tank.Id], 30, 20, TargetLayer: SimWorld.UndergroundLayer));
        Run(world, 30 * SimWorld.TicksPerSecond, log);

        Assert.Equal(SimWorld.UndergroundLayer, tank.Layer);
        Assert.Equal((30, 20), tank.Position.Cell);
        Assert.False(tank.IsMoving);
        var changed = Assert.Single(log.OfType<UnitLayerChanged>());
        Assert.Equal((tank.Id, SimWorld.UndergroundLayer, 6, 20), (changed.UnitId, changed.Layer, changed.X, changed.Y));
    }

    [Fact]
    public void Surface_paths_detour_through_the_tunnel_when_the_surface_is_cut()
    {
        var world = World();
        var tank = world.SpawnUnit("TANK", 1, FixVec2.CellCenter(3, 22), stats: Tank());
        var log = new List<SimEvent>();

        world.Issue(new MoveCommand(1, [tank.Id], 37, 22));
        Run(world, 40 * SimWorld.TicksPerSecond, log);

        Assert.Equal(SimWorld.SurfaceLayer, tank.Layer);
        Assert.Equal((37, 22), tank.Position.Cell);
        Assert.Equal([1, 0], log.OfType<UnitLayerChanged>().Select(e => e.Layer));
    }

    [Fact]
    public void Without_entrances_units_stay_on_their_layer()
    {
        var world = World(entrances: false);
        var tank = world.SpawnUnit("TANK", 1, FixVec2.CellCenter(3, 18), stats: Tank());
        var miner = world.SpawnUnit("TANK", 1, FixVec2.CellCenter(10, 20), stats: Tank(), layer: SimWorld.UndergroundLayer);

        world.Issue(new MoveCommand(1, [tank.Id], 30, 20, TargetLayer: SimWorld.UndergroundLayer));
        world.Issue(new MoveCommand(1, [miner.Id], 10, 5));
        Run(world, 20 * SimWorld.TicksPerSecond);

        Assert.Equal(SimWorld.SurfaceLayer, tank.Layer);
        Assert.True(tank.Position.Cell.X < 20); // the wall still separates the surface halves
        Assert.Equal(SimWorld.UndergroundLayer, miner.Layer);
        Assert.True(world.Underground.IsPassable(miner.Position.Cell.X, miner.Position.Cell.Y));
    }

    [Fact]
    public void Layers_do_not_see_fight_or_push_each_other()
    {
        var world = World(entrances: false);
        var top = world.SpawnUnit("TOP", 1, FixVec2.CellCenter(12, 20), stats: Tank(8, Gun()));
        var bottom = world.SpawnUnit("BOTTOM", 2, FixVec2.CellCenter(12, 20), stats: Tank(8, Gun()), layer: SimWorld.UndergroundLayer);
        var position = (top.Position, bottom.Position);

        Run(world, 10 * SimWorld.TicksPerSecond);

        Assert.Equal(top.Stats.MaxHp, top.Hp);
        Assert.Equal(bottom.Stats.MaxHp, bottom.Hp);
        Assert.Equal(position, (top.Position, bottom.Position)); // stacked, yet no separation push
        Assert.False(world.IsVisibleTo(1, bottom));
        Assert.False(world.IsVisibleTo(2, top));
        Assert.True(world.IsCellVisible(2, 12, 20, SimWorld.UndergroundLayer));
        Assert.False(world.IsCellVisible(2, 12, 20));
        Assert.True(world.IsCellVisible(1, 12, 20));
        Assert.False(world.IsCellVisible(1, 12, 20, SimWorld.UndergroundLayer));

        // On the same layer they fight.
        var rival = world.SpawnUnit("RIVAL", 2, FixVec2.CellCenter(15, 20), stats: Tank(8, Gun()));
        Run(world, 5 * SimWorld.TicksPerSecond);
        Assert.True(rival.Hp < rival.Stats.MaxHp || top.Hp < top.Stats.MaxHp);
        Assert.Equal(bottom.Stats.MaxHp, bottom.Hp);
    }

    [Fact]
    public void Attack_orders_chase_targets_through_entrances()
    {
        var world = World();
        var hunter = world.SpawnUnit("HUNTER", 1, FixVec2.CellCenter(3, 20), stats: Tank(8, Gun()));
        var prey = world.SpawnUnit("PREY", 2, FixVec2.CellCenter(14, 20), stats: Tank(4), layer: SimWorld.UndergroundLayer);
        world.ScriptShowArea(1 << 1, 14, 20, 3, ticks: 60 * SimWorld.TicksPerSecond, layer: SimWorld.UndergroundLayer);

        world.Issue(new AttackCommand(1, [hunter.Id], prey.Id));
        Run(world, 30 * SimWorld.TicksPerSecond);

        Assert.Equal(SimWorld.UndergroundLayer, hunter.Layer);
        Assert.False(prey.IsAlive && prey.Hp == prey.Stats.MaxHp);
    }

    [Fact]
    public void Underground_buildings_block_the_underground_only_and_lost_entrances_stop_rides()
    {
        var world = World();
        world.SpawnStructure("UCSBEN2", 1, (20, 20), 0, new UnitStats { MaxHp = 100, Structure = new StructureStats() }, [(20, 20)], SimWorld.UndergroundLayer);
        Assert.False(world.Underground.IsPassable(20, 20));
        Assert.True(world.Nav.IsPassable(19, 20));

        var tank = world.SpawnUnit("TANK", 1, FixVec2.CellCenter(3, 20), stats: Tank());
        world.Issue(new MoveCommand(1, [tank.Id], 10, 20, TargetLayer: SimWorld.UndergroundLayer));
        var entrance = world.Units.First(u => u.TypeId == "EDBEN2" && u.Position.Cell == (6, 20));
        for (var i = 0; i < 20 * SimWorld.TicksPerSecond && tank.LiftTicks == 0; i++)
            world.Step();
        Assert.True(tank.LiftTicks > SimWorld.LiftDuration / 2);
        Assert.True(world.ScriptKillUnit(entrance.Id));
        Run(world, 3 * SimWorld.TicksPerSecond);

        Assert.Equal(SimWorld.SurfaceLayer, tank.Layer);
        Assert.False(tank.IsMoving);
        Assert.False(world.IsEntranceCell(6, 20));
        Assert.True(world.IsEntranceCell(34, 20));
    }

    private static UnitStats Digger(int ticksPerCell = 10) =>
        new() { MaxHp = 1800, CanBuild = true, Speed = Fix.FromInt(3), Builder = new BuilderStats { TunnelId = 36, TunnelTicks = ticksPerCell } };

    [Fact]
    public void Builders_dig_tunnels_cell_by_cell()
    {
        var world = World();
        var digger = world.SpawnUnit("EDUBU1", 1, FixVec2.CellCenter(3, 18), stats: Digger());
        var log = new List<SimEvent>();

        // The builder starts on the surface: it rides down at (6, 20) and digs south from that entrance's room.
        world.Issue(new DigTunnelCommand(1, [digger.Id], (6, 22), (6, 26)));
        Run(world, 40 * SimWorld.TicksPerSecond, log);

        Assert.Equal(SimWorld.UndergroundLayer, digger.Layer);
        Assert.Equal(UnitOrder.Idle, digger.Order);
        Assert.Equal([(6, 22), (6, 23), (6, 24), (6, 25), (6, 26)], log.OfType<TunnelDug>().Select(e => (e.X, e.Y)));
        Assert.All(log.OfType<TunnelDug>(), e => Assert.Equal(36, e.TunnelId & ~3));
        for (var y = 22; y <= 26; y++)
            Assert.True(world.Underground.IsPassable(6, y));

        // The new tunnel is usable.
        world.Issue(new MoveCommand(1, [digger.Id], 6, 26, SimWorld.UndergroundLayer));
        Run(world, 5 * SimWorld.TicksPerSecond);
        Assert.Equal((6, 26), digger.Position.Cell);
    }

    [Fact]
    public void Digging_needs_a_connection_and_stops_at_hard_rock()
    {
        var (surface, underground) = Grids();
        var plane = new byte[40 * 40];
        for (var i = 0; i < plane.Length; i++)
            plane[i] = underground.TerrainCost(i % 40, i / 40) == NavGrid.Blocked ? (byte)0x40 : (byte)8;
        plane[24 * 40 + 6] = 0x41; // hard rock below the near room
        var world = new SimWorld(surface, seed: 3);
        world.SetUnderground(underground, plane);
        var digger = world.SpawnUnit("EDUBU1", 1, FixVec2.CellCenter(6, 20), stats: Digger(), layer: SimWorld.UndergroundLayer);
        var log = new List<SimEvent>();

        world.Issue(new DigTunnelCommand(1, [digger.Id], (6, 22), (6, 26)));
        world.Issue(new DigTunnelCommand(1, [digger.Id], (15, 10), (18, 10)));
        Run(world, 10 * SimWorld.TicksPerSecond, log);

        Assert.Equal(["hard rock", "tunnel not connected"], log.OfType<CommandRejected>().Select(e => e.Reason));
        Assert.Empty(log.OfType<TunnelDug>());
        Assert.False(world.CanDig(6, 24));
        Assert.True(world.CanDig(6, 23));

        // A builder on the surface without an entrance on the way gives up at once instead of wandering off.
        var stranded = World(entrances: false);
        var surfaceDigger = stranded.SpawnUnit("EDUBU1", 1, FixVec2.CellCenter(3, 18), stats: Digger());
        log.Clear();
        stranded.Issue(new DigTunnelCommand(1, [surfaceDigger.Id], (6, 22), (6, 26)));
        Run(stranded, 3, log);
        Assert.Equal("tunnel not reachable", Assert.Single(log.OfType<CommandRejected>()).Reason);
        Assert.Equal((UnitOrder.Idle, false), (surfaceDigger.Order, surfaceDigger.IsMoving));
    }

    [Fact]
    public void Finished_surface_entrances_open_a_room_and_their_lower_end()
    {
        var world = World(entrances: false);
        var lower = new UnitStats { MaxHp = 750, Structure = new StructureStats { Role = StructureRole.TunnelEntrance } };
        world.StatsResolver = blueprint => blueprint == "EDBEN2" ? lower : new UnitStats { MaxHp = 100 };
        var upper = new UnitStats
        {
            MaxHp = 750, Structure = new StructureStats { Role = StructureRole.TunnelEntrance, TunnelId = 32, LowerEntrance = "EDBEN2" },
        };
        var entrance = world.SpawnStructure("EDBEN1", 1, (12, 30), 0, upper, [(12, 30), (12, 31)]);
        var log = new List<SimEvent>();

        Run(world, 2, log);

        var opened = Assert.Single(log.OfType<EntranceOpened>());
        Assert.Equal((entrance.Id, 12, 30), (opened.SurfaceId, opened.X, opened.Y));
        Assert.True(world.IsEntranceCell(12, 30));
        Assert.True(world.Nav.IsPassable(12, 30) && world.Nav.IsPassable(12, 31)); // the lift cell is free to drive onto
        Assert.Equal(9, log.OfType<TunnelDug>().Count());
        Assert.All(log.OfType<TunnelDug>(), e => Assert.Equal(32, e.TunnelId & ~3));
        Assert.Equal(SimWorld.UndergroundLayer, world.Find(opened.UndergroundId)!.Layer);

        // A tank on the surface can now drive into the new room.
        var tank = world.SpawnUnit("TANK", 1, FixVec2.CellCenter(8, 30), stats: Tank());
        world.Issue(new MoveCommand(1, [tank.Id], 13, 31, SimWorld.UndergroundLayer));
        Run(world, 15 * SimWorld.TicksPerSecond);
        Assert.Equal((SimWorld.UndergroundLayer, (13, 31)), (tank.Layer, tank.Position.Cell));
    }

    [Fact]
    public void Identical_command_streams_produce_identical_state_across_layers()
    {
        ulong Run(bool switchLayer)
        {
            var world = World();
            var ids = Enumerable.Range(0, 6).Select(i => world.SpawnUnit("TANK", 1, FixVec2.CellCenter(2 + i % 3, 18 + i / 3), stats: Tank()).Id).ToList();
            for (var tick = 0; tick < 1200; tick++)
            {
                if (tick == 0) world.Issue(new MoveCommand(1, ids, 30, 20, switchLayer ? SimWorld.UndergroundLayer : SimWorld.SurfaceLayer));
                if (tick == 500) world.Issue(new MoveCommand(1, ids.Take(3).ToList(), 37, 5));
                world.Step();
            }

            return world.StateHash();
        }

        Assert.Equal(Run(true), Run(true));
        Assert.NotEqual(Run(true), Run(false));
    }
}
