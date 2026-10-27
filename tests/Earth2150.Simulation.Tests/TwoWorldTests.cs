using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Replay;
using Earth2150.Simulation.Units;
using Xunit;

namespace Earth2150.Simulation.Tests;

/// <summary>
/// Two worlds in lockstep (a campaign mission and its home base, see Earth2150.Mission.Campaigns.CampaignWorldLink):
/// stepped on the same ticks they stay deterministic, the main world's state hash covers the linked one, one command log
/// records and replays both (world tags), snapshots restore a world exactly, and units, credits and launches move
/// between the worlds through landing zones, transport bases and space ports.
/// </summary>
public class TwoWorldTests
{
    private static readonly WeaponStats Gun = new()
    {
        Id = "TESTGUN", Range = Fix.FromInt(6), Damage = 30, ShootDelay = 12, ProjectileSpeed = Fix.FromRatio(1, 2),
    };

    private static readonly UnitStats Tank = new() { MaxHp = 300, Cost = 400, BuildTicks = 80, Weapons = [Gun] };
    private static readonly UnitStats Factory = new() { MaxHp = 3000, Cost = 1000, BuildTicks = 200, Speed = Fix.Zero, Structure = new StructureStats { Role = StructureRole.Factory } };
    private static readonly UnitStats Zone = new() { MaxHp = 300, Cost = 500, BuildTicks = 100, Speed = Fix.Zero, Structure = new StructureStats { Role = StructureRole.LandingZone } };
    private static readonly UnitStats Port = new()
    {
        MaxHp = 6000, Cost = 1500, BuildTicks = 100, Speed = Fix.Zero, Structure = new StructureStats { Role = StructureRole.SpacePort, ShipmentSize = 10000 },
    };

    private static readonly UnitStats TransportBase = new()
    {
        MaxHp = 3000, Cost = 1500, BuildTicks = 100, Speed = Fix.Zero,
        Structure = new StructureStats { Role = StructureRole.Refinery, SmeltTicks = 1, ShipsResources = true, ShipmentSize = 2000 },
    };

    private static UnitStats Stats(string blueprint) => blueprint switch
    {
        "FACTORY" => Factory, "ZONE" => Zone, "PORT" => Port, "TRANSPORTBASE" => TransportBase, _ => Tank,
    };

    private static List<(int X, int Y)> Square(int x, int y, int size = 3) =>
        Enumerable.Range(0, size * size).Select(i => (x + i % size, y + i / size)).ToList();

    /// <summary>A small world: player 1's factory, landing zone and tanks, an enemy (player 2) with tanks.</summary>
    private static SimWorld NewWorld(int size, ulong seed, bool spacePort = false)
    {
        var world = new SimWorld(new NavGrid(size, size), seed) { StatsResolver = Stats };
        world.SetMoney(1, 8000);
        world.SetMoney(2, 4000);
        world.SpawnStructure("FACTORY", 1, (6, 6), 0, Factory, Square(6, 6));
        world.SpawnStructure("ZONE", 1, (14, 6), 0, Zone, Square(14, 6, 2));
        if (spacePort)
            world.SpawnStructure("PORT", 1, (6, 14), 0, Port, Square(6, 14));
        for (var i = 0; i < 4; i++)
            world.SpawnUnit("TANK", 1, FixVec2.CellCenter(10 + i, 12), 0, Tank);
        for (var i = 0; i < 3; i++)
            world.SpawnUnit("TANK", 2, FixVec2.CellCenter(size - 6 + i % 2, size - 6 - i), 32768, Tank);
        return world;
    }

    /// <summary>The pair: a 40×40 "mission" (clock) and a 24×24 "base" whose hash is mixed into the mission's.</summary>
    private static (SimWorld Mission, SimWorld Base) NewPair()
    {
        var mission = NewWorld(40, 2150);
        var base_ = NewWorld(24, 77, spacePort: true);
        mission.LinkedHash = base_.StateHash;
        mission.CanTravelTo = (player, destination) => destination == 2 && base_.HasLandingZone(player);
        base_.CanTravelTo = (player, destination) => destination == 0 && mission.HasLandingZone(player);
        return (mission, base_);
    }

    /// <summary>Scripted input to both worlds between ticks.</summary>
    private static void Input(SimWorld mission, SimWorld base_, Random random)
    {
        if (random.Next(15) != 0)
            return;
        var world = random.Next(2) == 0 ? mission : base_;
        var own = world.Units.Where(u => u.Owner == 1 && !u.IsStructure).Select(u => u.Id).ToList();
        var size = world.Nav.Width;
        switch (random.Next(4))
        {
            case 0 when own.Count > 0:
                world.Issue(new MoveCommand(1, own.Take(random.Next(1, own.Count + 1)).ToList(), random.Next(2, size - 2), random.Next(2, size - 2)));
                break;
            case 1 when own.Count > 0:
                world.Issue(new AttackMoveCommand(1, own, random.Next(2, size - 2), random.Next(2, size - 2)));
                break;
            case 2 when world.Units.FirstOrDefault(u => u.Owner == 1 && u.Stats.Structure?.Role == StructureRole.Factory) is { } factory:
                world.Issue(new ProduceCommand(1, factory.Id, "TANK"));
                break;
            default:
                if (own.Count > 0)
                    world.Issue(new StopCommand(1, [own[0]]));
                break;
        }
    }

    /// <summary>The link's part of a tick in these tests: units that boarded land in the other world at once.</summary>
    private static void Link(SimWorld mission, SimWorld base_)
    {
        foreach (var d in mission.TakeDepartures())
            base_.Arrive(d.Owner, [d.Unit], 0);
        foreach (var d in base_.TakeDepartures())
            mission.Arrive(d.Owner, [d.Unit], 2);
        foreach (var s in mission.TakeShipments())
            base_.ReceiveShipment(s.Owner, s.Amount);
    }

    /// <summary>Plays both worlds with recorded input; returns the log, the hashes per tick and the worlds.</summary>
    private static (CommandLog Log, List<ulong> Hashes, SimWorld Mission, SimWorld Base) Record(int ticks)
    {
        var (mission, base_) = NewPair();
        var recorder = new CommandRecorder();
        recorder.Attach(mission);
        recorder.AttachLinked(base_, 1, mission);
        var random = new Random(31);
        var hashes = new List<ulong>();
        for (var i = 0; i < ticks; i++)
        {
            Input(mission, base_, random); // between frames, to either world
            recorder.BeginTick(mission);
            hashes.Add(mission.StateHash());
            mission.Step();
            base_.Step(); // the linked world on the same tick
            Link(mission, base_);
        }

        return (recorder.Snapshot(mission), hashes, mission, base_);
    }

    [Fact]
    public void Two_worlds_step_deterministically_and_the_main_hash_covers_both()
    {
        var first = Record(1200);
        var second = Record(1200);
        Assert.Equal(first.Hashes, second.Hashes);
        Assert.Equal(first.Mission.StateHash(), second.Mission.StateHash());
        Assert.Equal(first.Base.StateHash(), second.Base.StateHash());
        Assert.Equal(first.Mission.Tick, first.Base.Tick);
        Assert.Contains(first.Log.Entries, e => e.World == 1); // commands to the base were recorded with its tag
        Assert.Contains(first.Log.Entries, e => e.World == 0 && e.Command != null);

        // A change in the linked world alone changes the main world's hash.
        var hash = first.Mission.StateHash();
        first.Base.SetMoney(1, first.Base.Player(1).Money + 1);
        Assert.NotEqual(hash, first.Mission.StateHash());
    }

    [Fact]
    public void One_log_replays_both_worlds_after_a_json_round_trip()
    {
        var (log, hashes, mission, base_) = Record(1000);
        var saved = CommandLog.FromJson(log.ToJson()); // the save file
        Assert.Equal(log.Entries.Count(e => e.World == 1), saved.Entries.Count(e => e.World == 1));

        var (replayMission, replayBase) = NewPair();
        var cursor = new ReplayCursor(saved) { LinkedWorld = world => world == 1 ? replayBase : null };
        var desync = cursor.PlayTo(replayMission, saved.EndTick, () =>
        {
            replayBase.Step();
            Link(replayMission, replayBase);
        });
        Assert.Null(desync);
        Assert.Equal(mission.StateHash(), replayMission.StateHash());
        Assert.Equal(base_.StateHash(), replayBase.StateHash());

        // Without routing the base world's commands, the replay drifts and a checkpoint catches it.
        var (lostMission, lostBase) = NewPair();
        var blind = new ReplayCursor(saved);
        Assert.NotNull(blind.PlayTo(lostMission, saved.EndTick, () =>
        {
            lostBase.Step();
            Link(lostMission, lostBase);
        }));
    }

    [Fact]
    public void A_snapshot_restores_the_world_exactly()
    {
        var (_, _, _, base_) = Record(600);
        base_.Issue(new ProduceCommand(1, base_.Units.First(u => u.Stats.Structure?.Role == StructureRole.Factory).Id, "TANK"));
        base_.Step();
        var snapshot = base_.CaptureSnapshot();
        var json = System.Text.Json.JsonSerializer.Serialize(snapshot);
        var back = System.Text.Json.JsonSerializer.Deserialize<WorldSnapshot>(json)!;

        SimWorld Restore()
        {
            var world = NewWorld(24, 77, spacePort: true); // the level as loaded
            world.ApplySnapshot(back);
            return world;
        }

        var a = Restore();
        var b = Restore();
        Assert.Equal(a.StateHash(), b.StateHash());
        var alive = base_.Units.Where(u => u.IsAlive).ToList();
        Assert.Equal(alive.Count, a.Units.Count);
        for (var i = 0; i < alive.Count; i++)
        {
            Assert.Equal(alive[i].TypeId, a.Units[i].TypeId);
            Assert.Equal(alive[i].Owner, a.Units[i].Owner);
            Assert.Equal(alive[i].Position, a.Units[i].Position);
            Assert.Equal(alive[i].Hp, a.Units[i].Hp);
            Assert.Equal(alive[i].ProductionQueue, a.Units[i].ProductionQueue);
        }

        Assert.Equal(base_.Player(1).Money, a.Player(1).Money);
        // The restored world goes on deterministically.
        for (var i = 0; i < 200; i++)
        {
            a.Step();
            b.Step();
        }

        Assert.Equal(a.StateHash(), b.StateHash());
    }

    // ---------------------------------------------------------------- the ground the player changed

    private static readonly BridgePieces Pieces = new("BR1", "BR2", "BR4", "BR6", "BR7");

    private static readonly UnitStats Builder = new()
    {
        MaxHp = 300, CanBuild = true, Speed = Fix.FromInt(4),
        Builder = new BuilderStats { Wall = "WALL", Bridge = Pieces, TunnelId = 36, TunnelTicks = 10, FlattenTicks = 10, TrenchTicks = 10 },
    };

    private static readonly UnitStats Truck = new() { MaxHp = 200, Speed = Fix.FromInt(4) };
    private static readonly UnitStats WallPiece = new() { MaxHp = 300, Cost = 10, BuildTicks = 20, Speed = Fix.Zero, Structure = new StructureStats(), Works = WorksKind.Wall };
    private static readonly UnitStats BridgePiece = new() { MaxHp = 100, Cost = 50, BuildTicks = 20, Speed = Fix.Zero, Structure = new StructureStats(), Works = WorksKind.Bridge };
    private static readonly UnitStats FencePost = new() { MaxHp = 100, Cost = 100, BuildTicks = 40, Speed = Fix.Zero, Structure = new StructureStats(), Works = WorksKind.LaserWall };
    private static readonly UnitStats LowerEntrance = new() { MaxHp = 750, Speed = Fix.Zero, Structure = new StructureStats { Role = StructureRole.TunnelEntrance } };

    private static readonly UnitStats UpperEntrance = new()
    {
        MaxHp = 750, Speed = Fix.Zero, Structure = new StructureStats { Role = StructureRole.TunnelEntrance, TunnelId = 32, LowerEntrance = "EN2" },
    };

    private static UnitStats GroundStats(string blueprint) => blueprint switch
    {
        "BUILDER" => Builder, "TRUCK" => Truck, "WALL" => WallPiece, "TOWER" => FencePost, "EN1" => UpperEntrance, "EN2" => LowerEntrance,
        _ when blueprint.StartsWith("BR", StringComparison.Ordinal) => BridgePiece,
        _ => Stats(blueprint),
    };

    /// <summary>
    /// A 48×48 base level as loaded: a river (cells x 20..25) under a plain at height 1000, a ridge along vertex column 4,
    /// the tunnels of an entrance pair at (6, 20) (a corridor east and a room), five builders and a truck.
    /// </summary>
    private static SimWorld GroundWorld()
    {
        const int size = 48, vertices = size + 1;
        var heights = new int[vertices * vertices];
        var water = new int[vertices * vertices];
        for (var y = 0; y < vertices; y++)
        {
            for (var x = 0; x < vertices; x++)
            {
                heights[y * vertices + x] = x is >= 21 and <= 25 ? 600 : x == 4 ? 1512 : 1000;
                water[y * vertices + x] = x is >= 20 and <= 26 ? 900 : 0;
            }
        }

        var nav = new NavGrid(size, size);
        var world = new SimWorld(nav, 2150) { StatsResolver = GroundStats, Heights = new TerrainHeights(vertices, vertices, heights, water) };
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                var (cost, wet) = world.Heights.CellRule(x, y);
                nav.SetTerrainCost(x, y, cost);
                nav.SetWater(x, y, wet);
            }
        }

        var underground = new NavGrid(size, size, NavGrid.Blocked);
        var plane = Enumerable.Repeat((byte)0x40, size * size).ToArray();
        void Open(int x, int y)
        {
            underground.SetTerrainCost(x, y, NavGrid.Normal);
            plane[y * size + x] = 8;
        }

        for (var x = 5; x <= 12; x++)
            Open(x, 20);
        for (var dy = -1; dy <= 1; dy++)
        {
            for (var dx = -1; dx <= 1; dx++)
                Open(6 + dx, 20 + dy);
        }

        world.SetUnderground(underground, plane);
        world.SpawnStructure("EN1", 1, (6, 20), 0, LowerEntrance, []);
        world.SpawnStructure("EN2", 1, (6, 20), 0, LowerEntrance, [], SimWorld.UndergroundLayer);
        world.SetMoney(1, 20000);
        for (var i = 0; i < 5; i++)
            world.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(10 + 2 * i, 14), 0, Builder);
        world.SpawnUnit("TRUCK", 1, FixVec2.CellCenter(14, 21), 0, Truck);
        return world;
    }

    /// <summary>Everything a unit could notice of the ground, cell by cell and vertex by vertex.</summary>
    private static string Ground(SimWorld world)
    {
        var text = new System.Text.StringBuilder();
        for (var y = 0; y < world.Nav.Height; y++)
        {
            for (var x = 0; x < world.Nav.Width; x++)
            {
                text.Append(world.Nav.TerrainCost(x, y)).Append(world.Nav.IsOccupied(x, y) ? 'o' : '.').Append(world.Nav.IsWater(x, y) ? 'w' : '.')
                    .Append(world.Nav.IsPassable(x, y) ? 'p' : '.').Append(world.Underground.IsPassable(x, y) ? 'u' : '.').Append(world.TunnelValueAt(x, y))
                    .Append(world.WorksAt(x, y)?.TypeId ?? "-").Append(' ');
            }

            text.AppendLine();
        }

        for (var y = 0; y <= world.Nav.Height; y++)
        {
            for (var x = 0; x <= world.Nav.Width; x++)
                text.Append(world.Heights![x, y]).Append(' ');
        }

        return text.ToString();
    }

    [Fact]
    public void Levelled_ground_trenches_tunnels_entrances_bridges_walls_and_fences_are_carried_exactly()
    {
        // The player changes the base: levels the ridge, digs a trench and a tunnel, builds an entrance, a bridge, a wall
        // and a laser fence.
        var world = GroundWorld();
        var builders = world.Units.Where(u => u.TypeId == "BUILDER").Select(u => u.Id).ToList();
        world.Issue(new FlattenCommand(1, [builders[0]], (2, 30), (5, 33)));
        world.Issue(new DigTrenchCommand(1, [builders[1]], (12, 36), (12, 40)));
        world.Issue(new DigTunnelCommand(1, [builders[2]], (6, 22), (6, 26)));
        world.Issue(new BuildBridgeCommand(1, [builders[3]], (19, 30), (26, 30), Wide: false));
        world.Issue(new BuildWallCommand(1, [builders[4]], (12, 9), (16, 9)));
        world.Issue(new BuildWallCommand(1, [], (6, 6), (14, 6), "TOWER"));
        world.SpawnStructure("EN1", 1, (30, 42), 0, UpperEntrance, []); // a new entrance: opens a room and its lower end
        for (var i = 0; i < 4000; i++)
            world.Step();

        Assert.Empty(world.TerraformJobs);
        Assert.All(builders.Select(world.Find), b => Assert.True(b!.Order == UnitOrder.Idle,
            $"builder {b.Id} at {b.Position.Cell} on layer {b.Layer}: {b.Order}; sites " + string.Join(", ", world.Units.Where(u => u.UnderConstruction).Select(u => $"{u.TypeId}@{u.Position.Cell}"))));
        Assert.Equal((20 * 1000 + 5 * 1512) / 25, world.Heights![3, 31]); // levelled: 5 ridge corners of 25 lift the plain
        Assert.Equal(1000 - SimWorld.TrenchDepth, world.Heights[12, 38]);
        Assert.True(world.Underground.IsPassable(6, 26));
        Assert.True(world.Underground.IsPassable(31, 43)); // the new entrance's room
        Assert.True(world.Nav.IsPassable(22, 30)); // the bridge
        Assert.False(world.Nav.IsPassable(14, 9)); // the wall
        Assert.False(world.Nav.IsPassable(8, 6)); // the laser beam
        Assert.Contains(world.LaserLinks, l => l.Active);

        // Carried (through JSON, as in the campaign state) and restored onto the level as loaded, twice.
        var snapshot = world.CaptureSnapshot();
        var json = System.Text.Json.JsonSerializer.Serialize(snapshot);
        Assert.Equal(WorldSnapshot.CurrentVersion, snapshot.Version);
        Assert.NotEmpty(snapshot.Heights);
        Assert.NotEmpty(snapshot.Tunnels);
        Assert.NotEmpty(snapshot.BridgeDecks);
        SimWorld Restore()
        {
            var level = GroundWorld();
            level.ApplySnapshot(System.Text.Json.JsonSerializer.Deserialize<WorldSnapshot>(json)!);
            return level;
        }

        var a = Restore();
        var b = Restore();
        Assert.Equal(Ground(world), Ground(a)); // the same ground, cell by cell
        Assert.Equal(json, System.Text.Json.JsonSerializer.Serialize(a.CaptureSnapshot())); // and carried again unchanged
        Assert.Equal(a.StateHash(), b.StateHash());
        Assert.True(a.IsEntranceCell(30, 42));

        // The restored base works like the one left behind: the truck drives over the bridge and down the new tunnel,
        // the trench is not dug again, and a bridge piece shot away drops back into the river.
        var truck = a.Units.First(u => u.TypeId == "TRUCK");
        a.Issue(new MoveCommand(1, [truck.Id], 30, 30));
        b.Issue(new MoveCommand(1, [b.Units.First(u => u.TypeId == "TRUCK").Id], 30, 30));
        for (var i = 0; i < 400; i++)
        {
            a.Step();
            b.Step();
        }

        Assert.Equal((30, 30), truck.Position.Cell);
        Assert.Equal(a.StateHash(), b.StateHash());
        Assert.Equal("site blocked", a.PlanTrench(1, (12, 36), (12, 40)).Problem);
        a.Issue(new MoveCommand(1, [truck.Id], 6, 26, SimWorld.UndergroundLayer));
        for (var i = 0; i < 600; i++)
            a.Step();
        // The digger stands at the end of the tunnel (one unit to a cell), so the truck stops in front of it.
        Assert.Equal(SimWorld.UndergroundLayer, truck.Layer);
        Assert.Equal(6, truck.Position.Cell.X);
        Assert.InRange(truck.Position.Cell.Y, 25, 26);
        a.ScriptKillUnit(a.WorksAt(22, 30)!.Id);
        a.Step();
        Assert.Contains(a.Events, e => e is BridgeCollapsed { X: 22, Y: 30 });
        Assert.False(a.Nav.IsPassable(22, 30));
    }

    [Fact]
    public void Units_fly_between_landing_zones_and_keep_their_state()
    {
        var (mission, base_) = NewPair();
        var tank = mission.Units.First(u => u.Owner == 1 && !u.IsStructure);
        mission.ScriptDamageUnit(tank.Id, 100);
        var hp = tank.Hp;
        var zone = mission.Units.First(u => u.Stats.Structure?.Role == StructureRole.LandingZone);
        mission.Issue(new TravelCommand(1, [tank.Id], 2));
        var arrived = new List<Unit>();
        for (var i = 0; i < 600 && arrived.Count == 0; i++)
        {
            mission.Step();
            base_.Step();
            foreach (var d in mission.TakeDepartures())
                arrived.AddRange(base_.Arrive(d.Owner, [d.Unit], 0));
        }

        Assert.Single(arrived);
        Assert.Null(mission.Find(tank.Id)); // it left the mission
        Assert.Equal(hp, arrived[0].Hp);
        Assert.Equal(tank.TypeId, arrived[0].TypeId);
        var baseZone = base_.Units.First(u => u.Stats.Structure?.Role == StructureRole.LandingZone);
        var (x, y) = arrived[0].Position.Cell;
        Assert.True(System.Math.Max(System.Math.Abs(x - baseZone.Position.Cell.X), System.Math.Abs(y - baseZone.Position.Cell.Y)) <= 6, $"landed at ({x}, {y})");
        Assert.True(zone.IsAlive);

        // Without a landing zone at the destination the order is refused; another order calls a trip off.
        base_.ScriptKillUnit(baseZone.Id);
        base_.Step();
        var other = mission.Units.First(u => u.Owner == 1 && !u.IsStructure);
        mission.Issue(new TravelCommand(1, [other.Id], 2));
        mission.Step();
        Assert.Contains(mission.Events, e => e is CommandRejected { Reason: "no landing zone at the destination" });
        Assert.Empty(mission.Travelling);
    }

    [Fact]
    public void Transport_bases_ship_credits_and_the_space_port_launches_them()
    {
        var (mission, base_) = NewPair();
        mission.ShipsResources = true;
        var station = mission.SpawnStructure("TRANSPORTBASE", 1, (20, 20), 0, TransportBase, Square(20, 20));
        var money = mission.Player(1).Money;
        mission.Issue(new ShipCreditsCommand(1, station.Id, 2000)); // "2000 ein"
        mission.Step();
        Assert.Equal(money - 2000, mission.Player(1).Money);
        var shipments = mission.TakeShipments();
        Assert.Single(shipments);
        Assert.Contains(mission.Events, e => e is ResourcesShipped { Amount: 2000 });

        base_.SetSpacePort(1, 0, 40000, 4);
        base_.ReceiveShipment(1, 9000);
        var port = base_.Units.First(u => u.Stats.Structure?.Role == StructureRole.SpacePort);
        base_.Issue(new SpacePortCreditsCommand(1, port.Id, 5000)); // "5000 ein": 14,000 in the store
        for (var i = 0; i < 2 * SimWorld.TicksPerSecond; i++)
            base_.Step();
        var state = base_.SpacePortOf(1)!;
        Assert.Equal(50000, state.Launched);
        Assert.Equal(4000, state.Store);
        Assert.Equal(5, state.Launches);
        base_.Issue(new SpacePortCreditsCommand(1, port.Id, -5000)); // "5000 aus" with only 4000 left: refused
        base_.Step();
        Assert.Contains(base_.Events, e => e is CommandRejected { Reason: "space port store empty" });
    }
}
