using System.Text.Json;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;
using Xunit;

namespace Earth2150.Simulation.Tests;

/// <summary>Teleporters: connecting them and sending vehicles through (SimWorld.Teleport).</summary>
public class TeleportTests
{
    /// <summary>
    /// UCSBTE as the rules give it: 2 × 3 cells, the pad on (1, 1) (PR), the door at (2, 1) (MV); with
    /// <paramref name="power"/> it needs 50 power from a network (otherwise it works without, to keep power out of the way).
    /// </summary>
    private static UnitStats Teleporter(bool power = false) => new()
    {
        MaxHp = 1500, Speed = Fix.Zero, SightRadius = 8,
        Structure = new StructureStats { Role = StructureRole.Teleporter, Entry = (1, 1), Exit = (2, 1), PowerNeeded = power ? 50 : 0 },
    };

    /// <summary>UCSBPP: 400 power for buildings within 8 cells.</summary>
    private static UnitStats Plant() => new()
    {
        MaxHp = 2400, Speed = Fix.Zero,
        Structure = new StructureStats { Role = StructureRole.PowerPlant, PowerProduced = 400, PowerRange = 8, ConnectRange = 16 },
    };

    private static UnitStats Tank(MovementClass movement = MovementClass.Ground) => new() { MaxHp = 600, Speed = Fix.FromInt(2), SightRadius = 8, Movement = movement };

    /// <summary>A vehicle that can be in a platoon (they take units with weapons).</summary>
    private static UnitStats ArmedTank() => new()
    {
        MaxHp = 600, Speed = Fix.FromInt(2), SightRadius = 8,
        Weapons = [new WeaponStats { Id = "GUN", Range = Fix.FromInt(5), Damage = 40, ShootDelay = 10 }],
    };

    private static List<(int X, int Y)> Footprint(int x, int y) => [(x, y), (x + 1, y), (x, y + 1), (x + 1, y + 1), (x, y + 2), (x + 1, y + 2)];

    private static SimWorld World() => new(new NavGrid(64, 64), seed: 7)
    {
        StatsResolver = b => b switch { "UCSBTE" => Teleporter(), "UCSBPP" => Plant(), _ => Tank() },
    };

    private static Unit Build(SimWorld world, int owner, int x, int y, bool power = false) =>
        world.SpawnStructure("UCSBTE", owner, (x, y), 0, Teleporter(power), Footprint(x, y));

    private static List<SimEvent> Run(SimWorld world, int ticks)
    {
        var log = new List<SimEvent>();
        for (var i = 0; i < ticks; i++)
        {
            world.Step();
            log.AddRange(world.Events);
        }

        return log;
    }

    [Fact]
    public void A_teleporter_connects_one_way_to_an_own_or_allied_teleporter_only()
    {
        var world = World();
        world.Scripting.SetRelation(1, 3, Scripting.Relation.Ally);
        world.Scripting.SetRelation(3, 1, Scripting.Relation.Ally);
        var a = Build(world, 1, 10, 10);
        var b = Build(world, 1, 40, 40);
        var allied = Build(world, 3, 10, 40);
        var enemy = Build(world, 2, 40, 10);
        var tank = world.SpawnUnit("TANK", 1, FixVec2.CellCenter(20, 20), stats: Tank());

        world.Issue(new SetTeleportDestinationCommand(1, a.Id, b.Id));
        var log = Run(world, 1);
        Assert.Equal(b.Id, a.TeleportDestinationId);
        Assert.Equal(0, b.TeleportDestinationId); // one way: the way back is b's own connection
        Assert.Contains(log, e => e is TeleporterConnected c && c.TeleporterId == a.Id && c.DestinationId == b.Id);

        world.Issue(new SetTeleportDestinationCommand(1, b.Id, b.Id)); // itself
        world.Issue(new SetTeleportDestinationCommand(1, b.Id, enemy.Id)); // an enemy's
        world.Issue(new SetTeleportDestinationCommand(1, b.Id, tank.Id)); // not a teleporter
        world.Issue(new SetTeleportDestinationCommand(2, a.Id, enemy.Id)); // somebody else's teleporter
        log = Run(world, 1);
        Assert.Equal(0, b.TeleportDestinationId);
        Assert.Equal(b.Id, a.TeleportDestinationId);
        Assert.Equal(4, log.Count(e => e is CommandRejected));

        world.Issue(new SetTeleportDestinationCommand(1, a.Id, allied.Id)); // an ally's: replaces the old one
        Run(world, 1);
        Assert.Equal(allied.Id, a.TeleportDestinationId);
    }

    [Fact]
    public void A_vehicle_driving_onto_the_pad_comes_out_at_the_destination_door()
    {
        var world = World();
        var a = Build(world, 1, 10, 10);
        var b = Build(world, 1, 50, 50);
        world.LinkTeleporters(a.Id, b.Id);
        var tank = world.SpawnUnit("TANK", 1, FixVec2.CellCenter(16, 11), stats: Tank());
        Run(world, 1);
        var pad = world.TeleporterPad(a);
        Assert.Equal((11, 11), pad);
        Assert.True(world.Nav.IsPassable(pad.X, pad.Y)); // the pad left the footprint once the teleporter stood
        Assert.True(world.IsTeleporterOpen(a));
        Assert.False(world.IsTeleporterOpen(b)); // not connected back

        world.Issue(new MoveCommand(1, [tank.Id], pad.X, pad.Y));
        var log = Run(world, 6 * SimWorld.TicksPerSecond);
        var jump = Assert.Single(log.OfType<UnitTeleported>());
        Assert.Equal((tank.Id, a.Id, b.Id), (jump.UnitId, jump.FromId, jump.ToId));
        Assert.Equal(world.ExitCell(b), (jump.ToX, jump.ToY));
        Assert.Equal((52, 51), world.ExitCell(b)); // the MV slot (2, 1) beside the 2 × 3 building
        Assert.True(System.Math.Abs(tank.Position.Cell.X - 52) <= 1 && System.Math.Abs(tank.Position.Cell.Y - 51) <= 1);
        Assert.Equal(UnitOrder.Idle, tank.Order);

        // b has no destination: its pad sends nobody back.
        world.Issue(new MoveCommand(1, [tank.Id], world.TeleporterPad(b).X, world.TeleporterPad(b).Y));
        log = Run(world, 4 * SimWorld.TicksPerSecond);
        Assert.Empty(log.OfType<UnitTeleported>());
        Assert.Equal(world.TeleporterPad(b), tank.Position.Cell);
    }

    [Fact]
    public void Without_power_or_with_a_lost_destination_the_pad_does_nothing()
    {
        var world = World();
        var a = Build(world, 1, 10, 10, power: true);
        var b = Build(world, 1, 50, 50, power: true);
        world.LinkTeleporters(a.Id, b.Id);
        var tank = world.SpawnUnit("TANK", 1, FixVec2.CellCenter(16, 11), stats: Tank());
        Run(world, 1);
        Assert.False(world.IsTeleporterWorking(a)); // no power network reaches it
        world.Issue(new MoveCommand(1, [tank.Id], 11, 11));
        var log = Run(world, 4 * SimWorld.TicksPerSecond);
        Assert.Empty(log.OfType<UnitTeleported>());
        Assert.Equal((11, 11), tank.Position.Cell);

        // A plant beside each: once both are connected (consumers retry every 80 ticks), the vehicle waiting on the pad goes.
        var plant = world.SpawnStructure("UCSBPP", 1, (14, 8), 0, Plant(), [(14, 8)]);
        world.SpawnStructure("UCSBPP", 1, (54, 48), 0, Plant(), [(54, 48)]);
        log = Run(world, SimWorld.PowerRetryTicks + 10);
        Assert.True(world.IsTeleporterWorking(a) && world.IsTeleporterWorking(b));
        Assert.Single(log.OfType<UnitTeleported>());

        world.ScriptKillUnit(b.Id);
        Run(world, 1);
        Assert.Null(world.TeleportDestinationOf(a));
        Assert.False(world.IsTeleporterOpen(a));
        Assert.True(plant.IsAlive);
    }

    /// <summary>Steps until <paramref name="unit"/> comes out of a teleporter; its order and where its path ends at that tick.</summary>
    private static (UnitOrder Order, (int X, int Y)? End) RunUntilTeleported(SimWorld world, Unit unit, int ticks)
    {
        for (var i = 0; i < ticks; i++)
        {
            world.Step();
            if (world.Events.OfType<UnitTeleported>().Any(t => t.UnitId == unit.Id))
                return (unit.Order, unit.CurrentPath.Count > 0 ? unit.CurrentPath[^1] : null);
        }

        throw new Xunit.Sdk.XunitException($"unit {unit.Id} never went through a teleporter in {ticks} ticks");
    }

    [Fact]
    public void A_vehicle_sent_onto_the_pad_drives_on_to_the_point_of_the_teleporter_it_comes_out_of_whoever_owns_it()
    {
        // Earth2150.exe: the mark of a unit sent into the teleporter (0x430570) goes with it to the partner (0x4274E0), which orders
        // it to its own point on leaving (0x430150), with no owner check.
        var world = World();
        var a = Build(world, 1, 10, 10);
        var b = Build(world, 1, 50, 50);
        world.LinkTeleporters(a.Id, b.Id);
        world.Issue(new SetRallyPointCommand(1, a.Id, 5, 30)); // the entrance's point is not the one that counts
        world.Issue(new SetRallyPointCommand(1, b.Id, 40, 56));
        var own = world.SpawnUnit("TANK", 1, FixVec2.CellCenter(16, 11), stats: Tank());
        var enemy = world.SpawnUnit("TANK", 2, FixVec2.CellCenter(16, 14), stats: Tank());
        Run(world, 1);
        Assert.Equal((5, 30), a.RallyPoint);
        Assert.Equal((40, 56), b.RallyPoint);
        Assert.NotEqual(a.RallyPoint, b.RallyPoint);

        var pad = world.TeleporterPad(a);
        world.Issue(new MoveCommand(1, [own.Id], pad.X, pad.Y));
        Assert.Equal((UnitOrder.Move, (40, 56)), RunUntilTeleported(world, own, 10 * SimWorld.TicksPerSecond));
        world.Issue(new MoveCommand(2, [enemy.Id], pad.X, pad.Y));
        Assert.Equal((UnitOrder.Move, (40, 56)), RunUntilTeleported(world, enemy, 10 * SimWorld.TicksPerSecond));
    }

    [Fact]
    public void A_platoon_sent_onto_the_pad_drives_on_to_the_point_of_the_exit_and_is_not_led_back_to_the_entrance()
    {
        // The platoon's move ends at the pad it was sent to; the members' way out of the partner is their own (DriveOnFrom).
        var world = World();
        var a = Build(world, 1, 10, 10);
        var b = Build(world, 1, 50, 50);
        world.LinkTeleporters(a.Id, b.Id);
        world.Issue(new SetRallyPointCommand(1, b.Id, 40, 56));
        var first = world.SpawnUnit("TANK", 1, FixVec2.CellCenter(16, 11), stats: ArmedTank());
        var second = world.SpawnUnit("TANK", 1, FixVec2.CellCenter(16, 13), stats: ArmedTank());
        world.Issue(new CreatePlatoonCommand(1, [first.Id, second.Id]));
        Run(world, 1);
        Assert.NotEqual(0, first.PlatoonId);
        Assert.Equal(first.PlatoonId, second.PlatoonId);

        var pad = world.TeleporterPad(a);
        world.Issue(new MoveCommand(1, [first.Id, second.Id], pad.X, pad.Y));
        var through = new HashSet<int>();
        for (var i = 0; i < 30 * SimWorld.TicksPerSecond; i++)
        {
            world.Step();
            foreach (var t in world.Events.OfType<UnitTeleported>())
                through.Add(t.UnitId);
        }

        Assert.Contains(first.Id, through); // the trigger: the leader came out of the partner
        Assert.True(System.Math.Max(System.Math.Abs(first.Position.Cell.X - 40), System.Math.Abs(first.Position.Cell.Y - 56)) <= 3, $"the leader ended at {first.Position.Cell}");
    }

    [Fact]
    public void A_vehicle_with_more_orders_in_its_list_goes_on_with_them_and_one_without_a_point_stays_at_the_door()
    {
        var world = World();
        var a = Build(world, 1, 10, 10);
        var b = Build(world, 1, 50, 50);
        var c = Build(world, 1, 30, 50);
        world.LinkTeleporters(a.Id, b.Id);
        world.LinkTeleporters(b.Id, c.Id);
        world.Issue(new SetRallyPointCommand(1, b.Id, 40, 56));
        var tank = world.SpawnUnit("TANK", 1, FixVec2.CellCenter(16, 11), stats: Tank());
        Run(world, 1);

        var pad = world.TeleporterPad(a);
        world.Issue(new MoveCommand(1, [tank.Id], pad.X, pad.Y));
        world.Issue(new MoveCommand(1, [tank.Id], 56, 40, Queue: OrderQueue.Append));
        Run(world, 1);
        Assert.Single(tank.Behaviour.QueuedOrders);
        var (order, _) = RunUntilTeleported(world, tank, 10 * SimWorld.TicksPerSecond);
        Assert.Equal(UnitOrder.Idle, order); // not sent on to b's point
        Run(world, 2);
        Assert.Equal((56, 40), tank.CurrentPath[^1]); // its next order

        // c has no point (the port keeps no default): a vehicle sent through b stays at c's door.
        world.Issue(new MoveCommand(1, [tank.Id], world.TeleporterPad(b).X, world.TeleporterPad(b).Y));
        Assert.Equal((UnitOrder.Idle, null), RunUntilTeleported(world, tank, 10 * SimWorld.TicksPerSecond));
    }

    [Fact]
    public void Only_the_owner_sets_the_point_of_a_finished_teleporter()
    {
        var world = World();
        world.SetMoney(1, 1000);
        var finished = Build(world, 1, 10, 10);
        world.Issue(new BuildCommand(1, [], "UCSBTE", 40, 40, 0));
        world.Step();
        var site = Assert.Single(world.Units, u => u.UnderConstruction);
        Assert.Equal(StructureRole.Teleporter, site.Stats.Structure?.Role);

        world.Issue(new SetRallyPointCommand(2, finished.Id, 5, 30)); // somebody else's teleporter
        world.Issue(new SetRallyPointCommand(1, site.Id, 6, 31)); // not finished
        Run(world, 1);
        Assert.Null(finished.RallyPoint);
        Assert.Null(site.RallyPoint);

        world.Issue(new SetRallyPointCommand(1, finished.Id, 5, 30)); // the owner's finished one takes it
        Run(world, 1);
        Assert.Equal((5, 30), finished.RallyPoint);
        Assert.Null(site.RallyPoint);
    }

    [Fact]
    public void Aircraft_fly_over_a_pad()
    {
        var world = World();
        var a = Build(world, 1, 10, 10);
        var b = Build(world, 1, 50, 50);
        world.LinkTeleporters(a.Id, b.Id);
        var heli = world.SpawnUnit("HELI", 1, FixVec2.CellCenter(16, 11), stats: Tank(MovementClass.Air));
        world.Issue(new MoveCommand(1, [heli.Id], 11, 11));
        var log = Run(world, 4 * SimWorld.TicksPerSecond);
        Assert.Empty(log.OfType<UnitTeleported>());
        Assert.True(System.Math.Abs(heli.Position.Cell.X - 11) <= 2 && System.Math.Abs(heli.Position.Cell.Y - 11) <= 2);
    }

    [Fact]
    public void The_pad_turns_with_the_building()
    {
        // Heading a quarter turn (16384): model (1, 1) → (-1, 1), MV (2, 1) → (-1, 2).
        var stats = Teleporter();
        Assert.Equal((9, 11), SimWorld.TeleporterPadOf(stats, (10, 10), 16384));
        Assert.Equal((11, 11), SimWorld.TeleporterPadOf(stats, (10, 10), 0));
        Assert.Equal((9, 9), SimWorld.TeleporterPadOf(stats, (10, 10), 32768));
    }

    [Fact]
    public void Teleporting_is_deterministic_and_connections_survive_a_snapshot()
    {
        SimWorld Setup()
        {
            var w = World();
            var a = Build(w, 1, 10, 10);
            var b = Build(w, 1, 50, 50);
            w.LinkTeleporters(a.Id, b.Id);
            w.Issue(new SetTeleportDestinationCommand(1, b.Id, a.Id));
            var ids = new List<int>();
            for (var i = 0; i < 4; i++)
                ids.Add(w.SpawnUnit("TANK", 1, FixVec2.CellCenter(16 + i, 14), stats: Tank()).Id);
            w.Step(); // the finished teleporters open their pads
            w.Issue(new MoveCommand(1, ids, 11, 11));
            return w;
        }

        var x = Setup();
        var y = Setup();
        var jumps = 0;
        for (var i = 0; i < 400; i++)
        {
            x.Step();
            y.Step();
            jumps += x.Events.OfType<UnitTeleported>().Count();
            Assert.Equal(x.StateHash(), y.StateHash());
        }

        Assert.True(jumps >= 1);
        var json = JsonSerializer.Serialize(x.CaptureSnapshot());
        var restored = World();
        restored.ApplySnapshot(JsonSerializer.Deserialize<WorldSnapshot>(json)!);
        Assert.Equal(x.StateHash(), restored.StateHash());
        Assert.All(x.Units.Where(u => u.TeleportDestinationId != 0), u => Assert.Equal(u.TeleportDestinationId, restored.Find(u.Id)!.TeleportDestinationId));
        for (var i = 0; i < 100; i++)
        {
            x.Step();
            restored.Step();
            Assert.Equal(x.StateHash(), restored.StateHash());
        }
    }
}
