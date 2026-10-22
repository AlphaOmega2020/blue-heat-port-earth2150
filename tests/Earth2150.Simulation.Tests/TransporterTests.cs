using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Replay;
using Earth2150.Simulation.Units;
using Xunit;

namespace Earth2150.Simulation.Tests;

/// <summary>
/// The original model of the two-world campaign (<see cref="TransportMode.Original"/>, SimWorld.Transporter and
/// <see cref="TransporterRoutes"/>): one transporter per player that hovers over the active landing zone, takes units on
/// board, flies with "Zur Mission / Zur Basis", is called from the other world, unloads, carries up to 5000 credits, waits
/// in the air without a landing zone, is replaced when shot down; deterministic, replayed from one log and carried in a
/// snapshot. The per-flight model (<see cref="TransportMode.Auto"/>) keeps its own commands (TwoWorldTests).
/// </summary>
public class TransporterTests
{
    private const int Mission = 0, Base = 2, Flight = 200;

    private static readonly UnitStats Tank = new()
    {
        MaxHp = 300, Cost = 400, BuildTicks = 80,
        Weapons = [new WeaponStats { Id = "GUN", Range = Fix.FromInt(6), Damage = 30, ShootDelay = 12, ProjectileSpeed = Fix.FromRatio(1, 2) }],
    };

    private static readonly UnitStats AntiAir = new()
    {
        MaxHp = 300, Cost = 400, BuildTicks = 80,
        Weapons = [new WeaponStats { Id = "AA", Range = Fix.FromInt(8), Damage = 400, ShootDelay = 5, CanTargetAir = true }],
    };

    private static readonly UnitStats Zone = new()
    {
        MaxHp = 300, Cost = 500, BuildTicks = 100, Speed = Fix.Zero, Structure = new StructureStats { Role = StructureRole.LandingZone, Transporter = "CRAFT" },
    };

    private static readonly UnitStats Craft = new() { MaxHp = 1500, Speed = Fix.Zero, Movement = MovementClass.Air, TransportCapacity = 10 };
    private static readonly UnitStats Factory = new() { MaxHp = 3000, Cost = 1000, BuildTicks = 200, Speed = Fix.Zero, Structure = new StructureStats { Role = StructureRole.Factory } };

    private static UnitStats Stats(string blueprint) => blueprint switch
    {
        "ZONE" => Zone, "CRAFT" => Craft, "FACTORY" => Factory, "AA" => AntiAir, _ => Tank,
    };

    /// <summary>A world with player 1's factory, landing zone (anchor (14, 6), pad (15, 6)) and four tanks.</summary>
    private static SimWorld NewWorld(int size, ulong seed, bool zone = true)
    {
        var world = new SimWorld(new NavGrid(size, size), seed) { StatsResolver = Stats };
        world.SetMoney(1, 8000);
        world.SpawnStructure("FACTORY", 1, (5, 5), 0, Factory, [(5, 5), (6, 5), (5, 6), (6, 6)]);
        if (zone)
            world.SpawnStructure("ZONE", 1, (14, 6), 0, Zone, [(14, 6)]);
        for (var i = 0; i < 4; i++)
            world.SpawnUnit("TANK", 1, FixVec2.CellCenter(10 + i, 14), 0, Tank);
        return world;
    }

    /// <summary>The two worlds of a campaign mission with the original transporter, which starts over the base's landing zone.</summary>
    private sealed class Game
    {
        public SimWorld MissionWorld { get; }
        public SimWorld BaseWorld { get; }
        public TransporterRoutes Routes { get; }
        public int Ticks { get; private set; }

        public Game(bool missionZone = true)
        {
            MissionWorld = NewWorld(40, 2150, missionZone);
            BaseWorld = NewWorld(24, 77);
            MissionWorld.LinkedHash = () => (ulong)(BaseWorld.StateHash() * 31 + (ulong)Routes!.Hash());
            Routes = new TransporterRoutes([(Mission, MissionWorld), (Base, BaseWorld)], [1], (_, _) => Flight);
            MissionWorld.CanTravelTo = (player, destination) => destination == Base && BaseWorld.ActiveLandingZone(player) != null;
            BaseWorld.CanTravelTo = (player, destination) => destination == Mission && MissionWorld.ActiveLandingZone(player) != null;
            Assert.NotNull(BaseWorld.CreateTransporter(1, docked: true));
        }

        public void Step()
        {
            MissionWorld.Step();
            AfterClock();
        }

        /// <summary>After the clock (mission) world's step: the base world's step, then the routes.</summary>
        public void AfterClock()
        {
            BaseWorld.Step();
            Ticks++;
            Routes.Tick(Ticks);
        }

        public void Run(int ticks, Func<bool>? until = null)
        {
            for (var i = 0; i < ticks && until?.Invoke() != true; i++)
                Step();
        }

        public TransporterState? In(SimWorld world) => world.TransporterOf(1);
        public Unit CraftIn(SimWorld world) => world.Find(In(world)!.UnitId)!;
    }

    private static List<int> Tanks(SimWorld world) => world.Units.Where(u => u is { Owner: 1, IsStructure: false, IsAlive: true } && u.TypeId == "TANK").Select(u => u.Id).ToList();

    [Fact]
    public void Units_board_the_transporter_it_flies_on_order_and_unloads_them_at_the_other_world()
    {
        var game = new Game();
        var craft = game.In(game.BaseWorld)!;
        Assert.Equal(TransporterPhase.Docked, craft.Phase);
        Assert.Equal((15, 6), game.CraftIn(game.BaseWorld).Position.Cell); // over the landing zone's pad
        Assert.True(game.BaseWorld.IsTransporterUnit(craft.UnitId));

        // Units drive up and board.
        var tanks = Tanks(game.BaseWorld);
        game.BaseWorld.Issue(new TravelCommand(1, tanks.Take(3).ToList(), Mission));
        game.Run(600, () => craft.Cargo.Count == 3);
        Assert.Equal(3, craft.Cargo.Count);
        Assert.Single(Tanks(game.BaseWorld));
        Assert.Empty(game.BaseWorld.Travelling);
        Assert.All(craft.Cargo, c => Assert.Equal(Base, c.World));

        // The transporter itself takes no movement orders.
        var at = game.CraftIn(game.BaseWorld).Position;
        game.BaseWorld.Issue(new MoveCommand(1, [craft.UnitId], 2, 2));
        game.Step();
        Assert.Equal(at, game.CraftIn(game.BaseWorld).Position);

        // "Zur Mission": it leaves, flies and comes down over the mission's landing zone with them on board.
        game.BaseWorld.Issue(new TransporterMoveCommand(1, craft.UnitId, Mission));
        game.Step();
        Assert.Equal(TransporterPhase.Leaving, craft.Phase);
        game.Run(SimWorld.TransporterLeaveTicks + 1, () => game.In(game.BaseWorld) == null);
        Assert.Null(game.In(game.BaseWorld));
        var flight = Assert.Single(game.Routes.InTransit);
        Assert.Equal(3, flight.Cargo.Count);
        Assert.Equal(Mission, flight.Destination);
        Assert.Equal(game.Ticks + Flight, flight.Arrives);
        game.Run(Flight + 1, () => game.In(game.MissionWorld) != null);
        var there = game.In(game.MissionWorld)!;
        Assert.Equal(TransporterPhase.Arriving, there.Phase);
        Assert.Equal(3, there.Cargo.Count);
        Assert.Equal((15, 6), game.CraftIn(game.MissionWorld).Position.Cell);
        game.Run(SimWorld.TransporterArriveTicks + 1, () => there.Phase == TransporterPhase.Docked);
        Assert.Equal(TransporterPhase.Docked, there.Phase);
        Assert.Empty(game.Routes.InTransit);

        // They stay on board until "Entladen"; then they come down one by one next to the pad.
        var before = Tanks(game.MissionWorld).Count;
        game.Run(40);
        Assert.Equal(before, Tanks(game.MissionWorld).Count);
        game.MissionWorld.Issue(new TransporterUnloadCommand(1, there.UnitId));
        game.Step();
        Assert.Equal(TransporterPhase.Unloading, there.Phase);
        game.Run(10 * SimWorld.TransporterUnloadTicks, () => there.Cargo.Count == 0);
        Assert.Empty(there.Cargo);
        Assert.Equal(before + 3, Tanks(game.MissionWorld).Count);
        Assert.All(Tanks(game.MissionWorld).Skip(before).Select(game.MissionWorld.Find), u =>
            Assert.True(System.Math.Max(System.Math.Abs(u!.Position.Cell.X - 15), System.Math.Abs(u.Position.Cell.Y - 6)) <= 3));
        Assert.Equal(TransporterPhase.Resting, there.Phase);
        game.Run(SimWorld.TransporterRestTicks + 1, () => there.Phase == TransporterPhase.Docked);
        Assert.Equal(TransporterPhase.Docked, there.Phase);
    }

    [Fact]
    public void Credits_fill_up_to_5000_fly_along_and_are_paid_out()
    {
        var game = new Game();
        var craft = game.In(game.BaseWorld)!;
        game.BaseWorld.SetMoney(1, 3000);
        game.BaseWorld.Issue(new TransporterMoneyCommand(1, craft.UnitId, Load: true));
        game.Step();
        Assert.Equal(3000, craft.Credits); // as much as the player had
        Assert.Equal(0, game.BaseWorld.Player(1).Money);
        game.BaseWorld.SetMoney(1, 9000);
        game.BaseWorld.Issue(new TransporterMoneyCommand(1, craft.UnitId, Load: true));
        game.BaseWorld.Issue(new TransporterMoneyCommand(1, craft.UnitId, Load: true));
        game.Step();
        Assert.Equal(SimWorld.TransporterCreditLoad, craft.Credits); // filled up to 5000, the second order refused
        Assert.Equal(7000, game.BaseWorld.Player(1).Money);
        Assert.Contains(game.BaseWorld.Events, e => e is CommandRejected { Reason: "transporter full" });

        // An empty transporter flies with the credits alone.
        game.BaseWorld.Issue(new TransporterMoveCommand(1, craft.UnitId, Mission));
        game.Run(SimWorld.TransporterLeaveTicks + Flight + SimWorld.TransporterArriveTicks + 10, () => game.In(game.MissionWorld) is { Phase: TransporterPhase.Docked });
        var there = game.In(game.MissionWorld)!;
        Assert.Equal(5000, there.Credits);
        var money = game.MissionWorld.Player(1).Money;
        game.MissionWorld.Issue(new TransporterMoneyCommand(1, there.UnitId, Load: false));
        game.Step();
        Assert.Equal(0, there.Credits);
        Assert.Equal(money + 5000, game.MissionWorld.Player(1).Money); // all on board, paid out at once
        game.MissionWorld.Issue(new TransporterMoneyCommand(1, there.UnitId, Load: false));
        game.Step();
        Assert.Contains(game.MissionWorld.Events, e => e is CommandRejected { Reason: "transporter empty" });
    }

    [Fact]
    public void The_active_landing_zone_calls_it_from_the_other_world()
    {
        var game = new Game();
        var zone = game.MissionWorld.ActiveLandingZone(1)!;
        game.MissionWorld.Issue(new CallTransporterCommand(1, zone.Id));
        game.Step();
        Assert.Equal(TransporterPhase.Leaving, game.In(game.BaseWorld)!.Phase);
        Assert.Equal(Mission, game.In(game.BaseWorld)!.Destination);
        game.Run(SimWorld.TransporterLeaveTicks + Flight + 10, () => game.In(game.MissionWorld) != null);
        Assert.NotNull(game.In(game.MissionWorld));

        // Called where it is, it refuses; a second landing zone set "Aktiv" is where it lands next time.
        game.MissionWorld.Issue(new CallTransporterCommand(1, zone.Id));
        game.Step();
        Assert.Contains(game.MissionWorld.Events, e => e is CommandRejected { Reason: "transporter is here" });
        var second = game.BaseWorld.SpawnStructure("ZONE", 1, (8, 16), 16384, Zone, [(8, 16)]);
        Assert.Equal(2, game.BaseWorld.LandingZoneCount(1));
        game.BaseWorld.Issue(new CallTransporterCommand(1, second.Id));
        game.Step();
        Assert.Contains(game.BaseWorld.Events, e => e is CommandRejected { Reason: "landing zone not active" });
        game.BaseWorld.Issue(new ActivateLandingZoneCommand(1, second.Id));
        game.BaseWorld.Issue(new CallTransporterCommand(1, second.Id));
        game.Run(SimWorld.TransporterArriveTicks + SimWorld.TransporterLeaveTicks + Flight + 20, () => game.In(game.BaseWorld) != null);
        Assert.Equal(game.BaseWorld.PadCellOf(second), game.CraftIn(game.BaseWorld).Position.Cell); // (8, 17): turned with the building
        Assert.Equal((8, 17), game.BaseWorld.PadCellOf(second));
    }

    [Fact]
    public void Without_a_landing_zone_at_the_destination_it_waits_in_the_air_and_a_lost_one_is_replaced()
    {
        var game = new Game(missionZone: false);
        var craft = game.In(game.BaseWorld)!;
        // No landing zone in the mission: "Zur Mission" is refused.
        game.BaseWorld.Issue(new TransporterMoveCommand(1, craft.UnitId, Mission));
        game.Step();
        Assert.Contains(game.BaseWorld.Events, e => e is CommandRejected { Reason: "no landing zone at the destination" });

        // A landing zone in the mission; the transporter leaves, then the zone is destroyed while it flies: it waits in the air.
        var zone = game.MissionWorld.SpawnStructure("ZONE", 1, (20, 20), 0, Zone, [(20, 20)]);
        game.BaseWorld.Issue(new TransporterMoveCommand(1, craft.UnitId, Mission));
        game.Run(SimWorld.TransporterLeaveTicks + 5);
        Assert.Single(game.Routes.InTransit);
        game.MissionWorld.ScriptKillUnit(zone.Id);
        game.Run(Flight + 50);
        Assert.Single(game.Routes.InTransit);
        Assert.Null(game.In(game.MissionWorld));
        var again = game.MissionWorld.SpawnStructure("ZONE", 1, (30, 10), 0, Zone, [(30, 10)]);
        game.Step();
        Assert.Empty(game.Routes.InTransit);
        Assert.Equal(game.MissionWorld.PadCellOf(again), game.CraftIn(game.MissionWorld).Position.Cell);

        // Shot down over the mission's landing zone with two units on board: a new one comes to the first active landing
        // zone (the mission area's before the base's), without them.
        game.Run(SimWorld.TransporterArriveTicks + 2);
        var there = game.In(game.MissionWorld)!;
        foreach (var id in Tanks(game.MissionWorld).Take(2))
            game.MissionWorld.Issue(new TravelCommand(1, [id], Base));
        game.Run(800, () => there.Cargo.Count == 2);
        Assert.Equal(2, there.Cargo.Count);
        var oldId = there.UnitId;
        game.MissionWorld.ScriptDamageUnit(oldId, 1499);
        Assert.Equal(1, game.MissionWorld.Find(oldId)!.Hp); // a unit with hit points (the rules' 1500)
        game.MissionWorld.ScriptKillUnit(oldId);
        game.Step();
        Assert.Contains(game.MissionWorld.Events, e => e is TransporterLost { Units: 2 });
        game.Step();
        Assert.Null(game.MissionWorld.Find(oldId));
        var fresh = game.In(game.MissionWorld);
        Assert.NotNull(fresh);
        Assert.NotEqual(oldId, fresh!.UnitId);
        Assert.Empty(fresh.Cargo);
        Assert.Equal(TransporterPhase.Arriving, fresh.Phase);
        Assert.Null(game.In(game.BaseWorld));
    }

    [Fact]
    public void The_modes_keep_their_own_commands()
    {
        var game = new Game();
        var craft = game.In(game.BaseWorld)!;
        var zone = game.BaseWorld.ActiveLandingZone(1)!;
        game.BaseWorld.Issue(new TransporterCreditsCommand(1, zone.Id, 5000));
        game.BaseWorld.Issue(new LaunchTransporterCommand(1, zone.Id, Mission));
        game.Step();
        Assert.Equal(2, game.BaseWorld.Events.Count(e => e is CommandRejected { Reason: "per-flight transporters are off" }));
        Assert.Equal(0, craft.Credits);

        var auto = NewWorld(24, 5);
        auto.CanTravelTo = (_, _) => true;
        auto.Issue(new TransporterUnloadCommand(1, 1));
        auto.Issue(new CallTransporterCommand(1, auto.Units.First(u => u.TypeId == "ZONE").Id));
        auto.Step();
        Assert.Equal(2, auto.Events.Count(e => e is CommandRejected { Reason: "no transporter of the original model" }));
        Assert.Empty(auto.Transporters);
    }

    /// <summary>Scripted input to both worlds, transporter commands included.</summary>
    private static void Input(Game game, Random random)
    {
        if (random.Next(12) != 0)
            return;
        var world = random.Next(2) == 0 ? game.MissionWorld : game.BaseWorld;
        var other = world == game.MissionWorld ? Base : Mission;
        var own = Tanks(world);
        var t = world.TransporterOf(1);
        var zone = world.ActiveLandingZone(1);
        switch (random.Next(7))
        {
            case 0 when own.Count > 0:
                world.Issue(new MoveCommand(1, own.Take(random.Next(1, own.Count + 1)).ToList(), random.Next(2, 20), random.Next(2, 20)));
                break;
            case 1 when own.Count > 0:
                world.Issue(new TravelCommand(1, own.Take(random.Next(1, own.Count + 1)).ToList(), other));
                break;
            case 2 when t != null:
                world.Issue(new TransporterMoveCommand(1, t.UnitId, other));
                break;
            case 3 when t != null:
                world.Issue(new TransporterUnloadCommand(1, t.UnitId));
                break;
            case 4 when t != null:
                world.Issue(new TransporterMoneyCommand(1, t.UnitId, random.Next(2) == 0));
                break;
            case 5 when zone != null:
                world.Issue(new CallTransporterCommand(1, zone.Id));
                break;
            default:
                if (world.Units.FirstOrDefault(u => u.TypeId == "FACTORY") is { } factory)
                    world.Issue(new ProduceCommand(1, factory.Id, "TANK"));
                break;
        }
    }

    private static (CommandLog Log, List<ulong> Hashes, Game Game, int Flights, int Unloaded) Record(int ticks)
    {
        var game = new Game();
        var recorder = new CommandRecorder();
        recorder.Attach(game.MissionWorld);
        recorder.AttachLinked(game.BaseWorld, 1, game.MissionWorld);
        var random = new Random(7);
        var hashes = new List<ulong>();
        int flights = 0, unloaded = 0;
        for (var i = 0; i < ticks; i++)
        {
            Input(game, random);
            recorder.BeginTick(game.MissionWorld);
            hashes.Add(game.MissionWorld.StateHash());
            game.Step();
            var events = game.MissionWorld.Events.Concat(game.BaseWorld.Events).ToList();
            flights += events.Count(e => e is TransporterLeft);
            unloaded += events.Count(e => e is UnitUnloaded);
        }

        return (recorder.Snapshot(game.MissionWorld), hashes, game, flights, unloaded);
    }

    [Fact]
    public void Two_worlds_with_the_transporter_are_deterministic_and_replay_from_one_log()
    {
        var first = Record(3000);
        var second = Record(3000);
        Assert.Equal(first.Hashes, second.Hashes);
        Assert.Contains(first.Log.Entries, e => e.Command is TransporterMoveCommand);
        Assert.Contains(first.Log.Entries, e => e.World == 1 && e.Command is TravelCommand);
        // The transporter flew back and forth and set units down.
        Assert.True(first.Flights >= 2, $"{first.Flights} flights");
        Assert.True(first.Unloaded >= 1, $"{first.Unloaded} units unloaded");

        var saved = CommandLog.FromJson(first.Log.ToJson());
        var replay = new Game();
        var cursor = new ReplayCursor(saved) { LinkedWorld = world => world == 1 ? replay.BaseWorld : null };
        var desync = cursor.PlayTo(replay.MissionWorld, saved.EndTick, replay.AfterClock);
        Assert.Null(desync);
        Assert.Equal(first.Game.MissionWorld.StateHash(), replay.MissionWorld.StateHash());

        // Without routing the base world's commands, the replay drifts and a checkpoint catches it.
        var blind = new Game();
        Assert.NotNull(new ReplayCursor(saved).PlayTo(blind.MissionWorld, saved.EndTick, blind.AfterClock));

        // The credits on board are in the main hash (the money is the same in both games).
        var (a, b) = (new Game(), new Game());
        a.BaseWorld.Issue(new TransporterMoneyCommand(1, a.In(a.BaseWorld)!.UnitId, Load: true));
        a.Step();
        b.Step();
        a.BaseWorld.SetMoney(1, 8000);
        b.BaseWorld.SetMoney(1, 8000);
        Assert.Equal(5000, a.In(a.BaseWorld)!.Credits);
        Assert.NotEqual(a.MissionWorld.StateHash(), b.MissionWorld.StateHash());
    }

    [Fact]
    public void A_snapshot_carries_the_transporter_in_the_middle_of_unloading_and_keeps_the_active_landing_zone()
    {
        var game = new Game();
        var second = game.BaseWorld.SpawnStructure("ZONE", 1, (8, 16), 0, Zone, [(8, 16)]);
        game.BaseWorld.Issue(new ActivateLandingZoneCommand(1, second.Id));
        game.BaseWorld.Issue(new TravelCommand(1, Tanks(game.BaseWorld).Take(2).ToList(), Mission));
        game.Run(600, () => game.In(game.BaseWorld)!.Cargo.Count == 2);
        var craft = game.In(game.BaseWorld)!;
        Assert.Equal(2, craft.Cargo.Count);
        game.BaseWorld.Issue(new TransporterMoneyCommand(1, craft.UnitId, Load: true)); // "5000 ein"
        game.BaseWorld.Issue(new TransporterUnloadCommand(1, craft.UnitId));
        game.Run(SimWorld.TransporterUnloadTicks + 2); // the first unit is out, the second still on board
        Assert.Equal((TransporterPhase.Unloading, 1, 5000), (craft.Phase, craft.Cargo.Count, craft.Credits));

        // The transporter is carried exactly with its world (its unit, phase, what is on board), as is the zone set "Aktiv".
        var snapshot = game.BaseWorld.CaptureSnapshot();
        Assert.Contains(snapshot.Entities, e => e.Type == "CRAFT");
        Assert.Single(snapshot.Transporters);
        Assert.Single(snapshot.ActiveLandingZones);
        var json = System.Text.Json.JsonSerializer.Serialize(snapshot);

        SimWorld Restore()
        {
            var world = NewWorld(24, 77);
            world.TransportMode = TransportMode.Original;
            world.WorldNumber = Base;
            world.ApplySnapshot(System.Text.Json.JsonSerializer.Deserialize<WorldSnapshot>(json)!);
            return world;
        }

        var a = Restore();
        var b = Restore();
        Assert.Equal(game.BaseWorld.StateHash(), a.StateHash());
        Assert.Equal(a.StateHash(), b.StateHash());
        Assert.Equal(json, System.Text.Json.JsonSerializer.Serialize(a.CaptureSnapshot())); // the same snapshot again
        var restored = a.TransporterOf(1)!;
        Assert.Equal((craft.UnitId, craft.Phase, craft.PhaseTick, 1, 5000), (restored.UnitId, restored.Phase, restored.PhaseTick, restored.Cargo.Count, restored.Credits));
        Assert.Equal(game.CraftIn(game.BaseWorld).Position, a.Find(restored.UnitId)!.Position);
        Assert.Equal(second.Position.Cell, a.ActiveLandingZone(1)!.Position.Cell);
        Assert.Null(a.RestoreTransporter(1, null, [], 0)); // it is there already

        // It goes on unloading and resting like the one left behind.
        for (var i = 0; i < SimWorld.TransporterRestTicks + 40; i++)
        {
            game.BaseWorld.Step();
            a.Step();
            b.Step();
        }

        Assert.Empty(restored.Cargo);
        Assert.Equal(TransporterPhase.Docked, restored.Phase);
        Assert.Equal(game.BaseWorld.StateHash(), a.StateHash());
        Assert.Equal(a.StateHash(), b.StateHash());
    }
}
