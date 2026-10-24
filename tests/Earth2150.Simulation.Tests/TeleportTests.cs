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
