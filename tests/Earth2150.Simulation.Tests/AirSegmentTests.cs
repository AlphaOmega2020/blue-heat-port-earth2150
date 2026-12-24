using System.Globalization;
using System.Text.Json;
using Earth2150.Simulation.Combat;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;
using Xunit;

namespace Earth2150.Simulation.Tests;

/// <summary>
/// The flight segments of aircraft (issue #103; SimWorld.AirSegments, AirLine and AirGround; rules in docs/roadmap/simulation.md "Flight
/// segments"). A flight is read as the chain of its segments, each written "kind ticks:height at its end/band": S a start, c a crossing,
/// E a stop, V a climb or descent on the spot, T 45° of a turn on the spot ("T3"). The expected chains are worked out from those rules.
/// </summary>
public class AirSegmentTests
{
    private const int Size = 64, Octant = 8192;
    private static readonly WeaponStats Rockets = new() { Id = "ROCKETS", Range = Fix.FromInt(6), Damage = 1, CanTargetAir = true, ShootDelay = 20 };
    private static readonly UnitStats Post = new() { MaxHp = 100_000, Speed = Fix.Zero };

    /// <summary>A building of one cell that takes the bands from the ground up to <paramref name="clearance"/> (exclusive) above it.</summary>
    private static UnitStats Building(byte clearance) => new()
    {
        MaxHp = 1000, Speed = Fix.Zero,
        Structure = new StructureStats
        {
            Role = StructureRole.None,
            Footprint = new FootprintShape([[(0, 0)], [(0, 0)], [(0, 0)], [(0, 0)]], [[0], [0], [0], [0]], [[clearance], [clearance], [clearance], [clearance]]),
        },
    };

    /// <summary>A building of one cell that takes the four lowest bands above it.</summary>
    private static readonly UnitStats Tower = Building(4);

    private static readonly UnitStats Balloon = new() { MaxHp = 100, Speed = Fix.Zero, Movement = MovementClass.Air };
    private static readonly UnitStats Tank = new() { MaxHp = 100, Speed = Fix.FromInt(4) };

    private static UnitStats Heli(int cost = 7) => new()
    {
        MaxHp = 100, Speed = Fix.FromRatio(20, cost), MoveDelay = cost, Movement = MovementClass.Air, TurnRate = 65536, SightRadius = 10, Weapons = [Rockets],
    };

    private static TerrainHeights Terrain(Func<int, int> height, Func<int, int>? water = null)
    {
        const int Vertices = Size + 1;
        var heights = Enumerable.Range(0, Vertices * Vertices).Select(i => height(i % Vertices)).ToArray();
        return new TerrainHeights(Vertices, Vertices, heights, water == null ? null : Enumerable.Range(0, heights.Length).Select(i => water(i % Vertices)).ToArray());
    }

    /// <summary>A world whose ground depends on x only, over an open grid.</summary>
    private static SimWorld World(Func<int, int>? height = null) =>
        new(new NavGrid(Size, Size), seed: 6) { StatsResolver = type => type switch { "POST" => Post, "TANK" => Tank, _ => Heli() }, Heights = Terrain(height ?? (_ => 0)) };

    private static Unit Spawn(SimWorld world, int x, int y, int heading = 0, int cost = 7) =>
        world.SpawnUnit("HELI", 1, FixVec2.CellCenter(x, y), heading, Heli(cost));

    private static EntityActivity? Activity(SimWorld world, Unit unit) => world.CaptureSnapshot().Entities.Single(e => e.Id == unit.Id).Activity;

    private static int[] Numbers(string text) => text.Split(',').Select(n => int.Parse(n, CultureInfo.InvariantCulture)).ToArray();

    /// <summary>Follows one aircraft tick by tick and writes down every segment it stages.</summary>
    private sealed class Flight(SimWorld world, Unit unit)
    {
        private int _turnsTo = -1;

        public List<string> Segments { get; } = [];
        /// <summary>The kind of the segment staged on the last tick (a letter), or null.</summary>
        public char? Staged { get; private set; }

        public void Step()
        {
            world.Step();
            Staged = null;
            var activity = Activity(world, unit);
            var turn = activity?.Turn is { } t ? Numbers(t) : null;
            if (turn != null && turn[1] != _turnsTo)
                Add('T', $"T{turn[0]}");
            _turnsTo = turn?[1] ?? -1;
            if (turn != null || activity?.Step is not { } step)
                return;
            var fields = Numbers(step);
            if (fields[4] != fields[5])
                return; // staged on an earlier tick
            var kind = "?ScEV"[fields[7]];
            Add(kind, $"{kind}{fields[4] / 64}:{Numbers(activity.Heights!)[2]}/{unit.AirBand}"); // Heights: every aircraft's snapshot has them

            void Add(char staged, string text)
            {
                Staged = staged;
                Segments.Add(text);
            }
        }

        /// <summary>Steps until the aircraft rests on its goal; returns the ticks from the first segment's staging to the end of the last.</summary>
        public int ToRest(int limit = 2000)
        {
            var ticks = 0;
            for (var i = 0; i < limit; i++)
            {
                Step();
                if (Segments.Count > 0 && !unit.StepActive && !unit.IsMoving)
                    return ticks;
                if (Segments.Count > 0)
                    ticks++;
            }

            throw new InvalidOperationException($"still flying after {limit} ticks: {this}");
        }

        /// <summary>Steps until a segment of a kind is staged that ends in a cell.</summary>
        public void Until(char kind, (int X, int Y) to, int limit = 500)
        {
            for (var i = 0; i < limit; i++)
            {
                Step();
                if (Staged == kind && unit.StepTo == to)
                    return;
            }

            throw new InvalidOperationException($"no {kind} to {to} within {limit} ticks: {this}");
        }

        /// <summary>The segments by kind and band only ("S/5 E/5 V/6"): for chains whose heights and times the test does not pin.</summary>
        public string Chain() => string.Join(' ', Segments.Select(s => s.Contains('/') ? s[0] + s[s.IndexOf('/')..] : s));

        public override string ToString() => string.Join(' ', Segments);
    }

    private static (int X, int Y) Towards(int octant, int cells) =>
        (cells * new[] { 1, 1, 0, -1, -1, -1, 0, 1 }[octant], cells * new[] { 0, 1, 1, 1, 0, -1, -1, -1 }[octant]);

    private static void Move(SimWorld world, Unit unit, int x, int y) => world.Issue(new MoveCommand(1, [unit.Id], x, y));

    /// <summary>The world as a snapshot written to text restores it, after an edit.</summary>
    private static (SimWorld World, Unit Unit) Restored(SimWorld world, Unit unit, Func<int, int>? height = null, Action<EntityActivity, WorldSnapshot>? edit = null)
    {
        var snapshot = JsonSerializer.Deserialize<WorldSnapshot>(JsonSerializer.Serialize(world.CaptureSnapshot()))!; // the text was just written
        edit?.Invoke(snapshot.Entities.Single(e => e.Id == unit.Id).Activity!, snapshot); // captured with the entity
        var copy = World(height);
        copy.ApplySnapshot(snapshot);
        return (copy, copy.Units.Single(u => u.Id == unit.Id));
    }

    // ---------------------------------------------------------------- time and direction

    [Fact]
    public void Forty_level_cells_take_a_start_39_crossings_and_a_stop_of_a_straight_step_each()
    {
        var world = World();
        var heli = Spawn(world, 10, 20);
        Move(world, heli, 50, 20);
        var flight = new Flight(world, heli);
        Assert.Equal(287, flight.ToRest());
        Assert.Equal("S7:640/4 " + string.Concat(Enumerable.Repeat("c7:640/4 ", 39)) + "E7:640/4", flight.ToString());
        Assert.Equal(FixVec2.CellCenter(50, 20), heli.Position);
    }

    public static TheoryData<int, int> Directions()
    {
        var data = new TheoryData<int, int>();
        for (var facing = 0; facing < 8; facing++)
        {
            for (var octant = 0; octant < 8; octant++)
                data.Add(facing, octant);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Directions))]
    public void From_rest_an_aircraft_starts_along_a_curve_up_to_90_degrees_off_and_turns_on_the_spot_beyond(int facing, int octant)
    {
        var world = World();
        var heli = Spawn(world, 30, 30, facing * Octant, cost: 8);
        var (x, y) = Towards(octant, 1);
        Move(world, heli, 30 + x, 30 + y);
        var flight = new Flight(world, heli);
        flight.ToRest();
        var off = System.Math.Abs(((octant - facing + 4) & 7) - 4);
        // With 8 ticks a cell the ticks are the eighths of a straight step; a turn of 45° takes three of them.
        var start = off switch
        {
            0 => "S8",
            1 => (facing & 1) != 0 ? "S20" : "S17",
            2 => "S17",
            _ => string.Concat(Enumerable.Repeat("T3 ", off)) + "S8",
        };
        Assert.Equal($"{start}:640/4 E8:640/4", flight.ToString());
        Assert.Equal((30 + x, 30 + y), heli.Position.Cell);
        Assert.Equal(octant * Octant, heli.Heading);
    }

    [Theory]
    [MemberData(nameof(Directions))]
    public void Under_way_an_aircraft_sent_elsewhere_curves_across_the_next_cell_and_stops_only_to_turn_back(int going, int octant)
    {
        var world = World();
        var heli = Spawn(world, 32, 32, going * Octant, cost: 8);
        var (gx, gy) = Towards(going, 1);
        Move(world, heli, 32 + 8 * gx, 32 + 8 * gy);
        var flight = new Flight(world, heli);
        flight.Until('c', (32 + 2 * gx, 32 + 2 * gy));
        flight.Segments.Clear();
        var (x, y) = Towards(octant, 2);
        Move(world, heli, 32 + 2 * gx + x, 32 + 2 * gy + y);
        flight.ToRest();
        var off = System.Math.Abs(((octant - going + 4) & 7) - 4);
        var straight = (octant & 1) != 0 ? 11 : 8;
        var turned = off switch
        {
            0 => $"c{straight}",
            1 => "c10",
            2 => (going & 1) != 0 ? "c10" : "c15",
            3 => "c17",
            _ => "E8:640/4 T3 T3 T3 T3 S8",
        };
        Assert.Equal($"{turned}:640/4 c{straight}:640/4 E8:640/4", flight.ToString());
        Assert.Equal((32 + 2 * gx + x, 32 + 2 * gy + y), heli.Position.Cell);
        Assert.Equal(octant * Octant, heli.Heading);
    }

    [Fact]
    public void On_a_curved_start_the_aircraft_leaves_the_centre_as_it_faces_and_reaches_the_corner_the_way_it_goes()
    {
        var world = World();
        var heli = Spawn(world, 30, 30, cost: 8); // facing east, sent south-east
        Move(world, heli, 33, 33);
        var flight = new Flight(world, heli);
        flight.Until('S', (31, 31));
        var position = heli.Position;
        for (var tick = 0; tick < 17; tick++)
        {
            flight.Step();
            Assert.InRange(heli.Heading, 1, Octant * 4 / 3); // the corner lies 45° off the centre: the curve swings a little past that
            Assert.True(heli.Position.X > position.X && heli.Position.Y >= position.Y, $"tick {tick}: {heli.Position} after {position}");
            Assert.True(heli.Position.X.ToFloat() - 30.5f >= heli.Position.Y.ToFloat() - 30.5f, $"tick {tick}: {heli.Position} is not on the side it faced");
            position = heli.Position;
        }

        Assert.Equal<char?>('c', flight.Staged); // staged on the tick the start ended
        Assert.Equal(Octant, heli.Heading);
        Assert.Equal(new FixVec2(Fix.FromInt(31), Fix.FromInt(31)), heli.Position); // the corner it enters the next cell at
    }

    [Fact]
    public void A_hull_between_two_directions_starts_from_the_nearer_one_and_ends_the_start_on_its_way()
    {
        var world = World();
        var heli = Spawn(world, 30, 30, 3000, cost: 8);
        Move(world, heli, 31, 30);
        var flight = new Flight(world, heli);
        flight.Until('S', (31, 30));
        Assert.Equal(3000, heli.Heading);
        flight.Step();
        Assert.InRange(heli.Heading, 2000, 2999); // it turns bit by bit, not at once
        flight.ToRest();
        Assert.Equal("S8:640/4 E8:640/4", flight.ToString());
        Assert.Equal(0, heli.Heading);
    }

    // ---------------------------------------------------------------- heights

    // A step of n levels (64 high) between x = 16 and 17, and slopes of n a cell; 5 or 14 cells flown east, 7 ticks a cell.
    [Theory]
    [InlineData(2, 105, "S7:640/4 c7:640/4 c7:648/4 c7:668/4 c7:650/3 c7:659/3 c7:679/3 c7:653/2 c7:645/2 c7:642/2 c7:641/2 c7:641/2 c7:683/3 c7:739/4 E7:767/4")]
    [InlineData(-2, 105, "S7:768/4 c7:768/4 c7:801/5 c7:795/5 c7:777/5 c7:796/6 c7:786/6 c7:774/6 c7:770/6 c7:769/6 c7:769/6 c7:769/6 c7:726/5 c7:669/4 E7:641/4")]
    [InlineData(4, 105, "S7:640/4 c7:640/4 c7:656/4 c7:654/3 c7:645/2 c7:675/2 c7:677/1 c7:653/0 c7:645/0 c7:642/0 c7:683/1 c7:739/2 c7:801/3 c7:864/4 E7:895/4")]
    [InlineData(-4, 105, "S7:896/4 c7:896/4 c7:921/5 c7:937/6 c7:910/6 c7:909/7 c7:916/8 c7:903/8 c7:899/8 c7:897/8 c7:854/7 c7:797/6 c7:735/5 c7:672/4 E7:641/4")]
    [InlineData(6, 105, "S7:640/4 c7:640/4 c7:665/4 c7:681/3 c7:654/1 c7:666/0 c7:707/0 c7:747/0 c7:761/0 c7:765/0 c7:809/1 c7:867/2 c7:929/3 c7:992/4 E7:1023/4")]
    [InlineData(-6, 105, "S7:1024/4 c7:1024/4 c7:1040/5 c7:1050/6 c7:1033/7 c7:1060/9 c7:1061/10 c7:1037/10 c7:986/9 c7:926/8 c7:864/7 c7:800/6 c7:736/5 c7:672/4 E7:640/4")]
    [InlineData(9, 119, "S7:640/4 c7:640/4 c7:677/4 c7:681/2 c14:760/2 c14:829/0 c7:877/0 c7:932/0 c7:950/0 c7:956/0 c7:1001/1 c7:1059/2 c7:1121/3 c7:1184/4 E7:1215/4")]
    [InlineData(-9, 133, "S7:1216/4 c7:1216/4 c7:1220/5 c7:1238/6 c7:1244/9 c7:1212/10 c7:1167/11 c14:1072/10 c14:998/9 c14:930/8 c14:865/7 c7:801/6 c7:737/5 c7:673/4 E7:641/4")]
    public void Over_a_plateau_the_band_follows_a_level_line_and_the_height_the_band(int levels, int ticks, string expected)
    {
        var world = World(x => x >= 16 ? System.Math.Max(levels, 0) * 64 : System.Math.Max(-levels, 0) * 64);
        var heli = Spawn(world, 10, 20);
        Move(world, heli, 24, 20);
        var flight = new Flight(world, heli);
        Assert.Equal(ticks, flight.ToRest());
        Assert.Equal(expected, flight.ToString());
    }

    [Theory]
    [InlineData(64, "S7:1344/4 c7:1408/4 c7:1472/4 c7:1536/4 c7:1600/4 E7:1632/4")] // 64 a cell: a straight step's time
    [InlineData(-64, "S7:4032/4 c7:3968/4 c7:3904/4 c7:3840/4 c7:3776/4 E7:3744/4")]
    [InlineData(66, "S7:1365/4 c14:1431/4 c14:1497/4 c14:1563/4 c14:1629/4 E7:1662/4")] // 66 a cell: twice that
    [InlineData(-66, "S7:4137/4 c14:4071/4 c14:4005/4 c14:3939/4 c14:3873/4 E7:3840/4")]
    [InlineData(124, "S7:2004/4 c14:2128/4 c14:2252/4 c14:2376/4 c14:2500/4 E7:2562/4")] // 31 off over the next centre: it goes on
    [InlineData(126, "S7:2025/4 E7:2056/4 S14:2151/4 c14:2277/4 c14:2403/4 c14:2529/4 E7:2592/4")] // 32 off: it stops and starts again
    [InlineData(-126, "S7:7317/4 E7:7286/4 S14:7191/4 c14:7065/4 c14:6939/4 c14:6813/4 E7:6750/4")]
    [InlineData(160, "V15:2640/9 S7:2688/8 c14:2784/7 c14:2880/6 c14:2976/5 c14:3072/4 E7:3120/4")] // steeper than a level a cell: up on the spot first
    public void On_a_slope_a_segment_lasts_the_longer_the_more_it_climbs_or_sinks(int slope, string expected)
    {
        var world = World(x => slope > 0 ? slope * x : -slope * (Size - x));
        var heli = Spawn(world, 10, 20);
        Move(world, heli, 15, 20);
        var flight = new Flight(world, heli);
        flight.ToRest();
        Assert.Equal(expected, flight.ToString());
    }

    [Theory]
    [InlineData(-1, "S7")] // 64 to climb
    [InlineData(-2, "S14")] // 65
    [InlineData(-32, "S14")] // 32 off its band's height: it starts from there
    [InlineData(-33, "V4")] // 33: it climbs on the spot first
    public void The_first_quarter_cell_of_height_is_free_and_a_start_forgives_32(int off, string expected)
    {
        Func<int, int> slope = x => 126 * x; // the next cell's height is 126 above this one's, half of that is the start's
        var world = World(slope);
        var heli = Spawn(world, 10, 20);
        world.Step();
        var level = heli.AirHeight;
        var (copy, unit) = Restored(world, heli, slope, (a, _) => a.Heights = $"{level + off},{level + off},{level + off}");
        Assert.Equal(level + off, unit.AirHeight);
        Assert.NotEqual(world.StateHash(), copy.StateHash()); // the height is part of the state
        Move(copy, unit, 11, 20);
        var flight = new Flight(copy, unit);
        flight.ToRest();
        Assert.StartsWith(expected + ":", flight.ToString());
    }

    [Theory]
    [InlineData(32, "")]
    [InlineData(34, "V4:874/4")] // 21 × (12 + 1) / 64 ticks
    [InlineData(64, "V5:904/4")] // a band's height: 21 × (15 + 1) / 64
    [InlineData(-34, "V4:806/4")]
    public void A_hovering_aircraft_follows_the_ground_when_it_moves_by_more_than_32(int moved, string expected)
    {
        var world = World(_ => 200);
        var heli = Spawn(world, 20, 20);
        var flight = new Flight(world, heli);
        flight.Step();
        Assert.Equal(840, heli.AirHeight);
        world.Heights = Terrain(_ => 200 + moved);
        for (var tick = 0; tick < 20; tick++)
            flight.Step();
        Assert.Equal(expected, flight.ToString());
        Assert.Equal(expected.Length > 0 ? 840 + moved : 840, heli.AirHeight);
        Assert.Equal(SimWorld.CruiseBand, heli.AirBand);
    }

    [Theory]
    [InlineData(0, 200)] // climbs on the spot
    [InlineData(200, 0)] // sinks on the spot
    public void A_climb_on_the_spot_after_a_flight_runs_alike_in_a_world_restored_at_rest(int before, int after)
    {
        var world = World(_ => before);
        var heli = Spawn(world, 30, 20, 4 * Octant); // the cost of the stats a restored world resolves
        Move(world, heli, 28, 20);
        new Flight(world, heli).ToRest();
        // Flown west it rests with the direction it entered its cell in; a snapshot at rest does not carry it.
        var (copy, restored) = Restored(world, heli, _ => before);
        Assert.Equal(world.StateHash(), copy.StateHash());
        world.Heights = Terrain(_ => after);
        copy.Heights = Terrain(_ => after);
        var climbing = 0;
        for (var tick = 0; tick < 30; tick++)
        {
            world.Step();
            copy.Step();
            Assert.Equal(heli.StepActive, restored.StepActive);
            if (heli.StepActive)
            {
                // Non-null: an aircraft with an active segment is captured with an activity that carries it (checked above for both worlds).
                Assert.Equal((int)StepKind.Vertical, Numbers(Activity(world, heli)!.Step!)[7]);
                Assert.Equal((int)StepKind.Vertical, Numbers(Activity(copy, restored)!.Step!)[7]);
                climbing++;
            }

            Assert.Equal(world.StateHash(), copy.StateHash());
        }

        Assert.InRange(climbing, 2, 29);
    }

    [Fact]
    public void The_height_moves_evenly_over_a_segment()
    {
        var world = World(x => 64 * x);
        var heli = Spawn(world, 10, 20);
        Move(world, heli, 20, 20);
        var flight = new Flight(world, heli);
        flight.Until('c', (12, 20));
        var from = heli.AirHeight;
        for (var tick = 1; tick <= 7; tick++)
        {
            flight.Step();
            Assert.Equal(from + 64 - 64 * (7 - tick) / 7, heli.AirHeight);
        }
    }

    [Fact]
    public void The_smoothed_ground_is_the_mean_of_25_cells_and_never_far_below_the_own_cell()
    {
        Assert.Equal(484, World(_ => 100).AirGroundAt(20, 20));
        Assert.Equal(484, World(_ => 101).AirGroundAt(20, 20)); // rounded down to an even height
        Assert.Equal(384 + 320 / 5, World(x => x >= 20 ? 640 : 0).AirGroundAt(17, 20)); // the column of 19, half way up, is one of five
        Assert.Equal(384 + (320 + 640) / 5, World(x => x >= 20 ? 640 : 0).AirGroundAt(18, 20));
        Assert.Equal(384 + 640 - 96, World(x => x is 20 or 21 ? 640 : 0).AirGroundAt(20, 20)); // a ridge: 96 below its top
        Assert.Equal(384, World(x => x <= 0 ? 1000 : 0).AirGroundAt(1, 20)); // the first cells in the west and north count as the own one
        // The last cell in the east (63) counts with its own height, 500 over the vertices 63 and 64, the one past it with the cell's own:
        // a mean of 100, which is 0 were the last cell left out.
        Assert.Equal(384 + 100, World(x => x >= 64 ? 1000 : 0).AirGroundAt(62, 20));
        Assert.Equal(384, new SimWorld(new NavGrid(Size, Size), seed: 6).AirGroundAt(20, 20));
    }

    [Fact]
    public void The_smoothed_ground_counts_water_banks_and_bridges()
    {
        var sea = World();
        sea.Heights = Terrain(_ => 0, x => x <= 20 ? 500 : 0);
        Assert.Equal(884, sea.AirGroundAt(10, 20));
        Assert.Equal(626, sea.AirGroundAt(20, 20)); // two columns of 500, the bank (250 − 32), two of 0
        var bridge = World();
        bridge.Nav.SetDeck(20, 20, true, 700);
        Assert.Equal(384 + 700 - 96, bridge.AirGroundAt(20, 20));
        Assert.Equal(384 + 700 / 25, bridge.AirGroundAt(22, 20));
    }

    // ---------------------------------------------------------------- what ends a flight

    public enum NewOrder { Stop, Land, Attack, Escort }

    [Theory]
    [InlineData(NewOrder.Stop)]
    [InlineData(NewOrder.Land)]
    [InlineData(NewOrder.Attack)]
    [InlineData(NewOrder.Escort)]
    public void An_order_that_ends_the_way_lets_the_aircraft_fly_its_segment_and_stop_at_the_centre(NewOrder order)
    {
        var world = World();
        var target = world.SpawnUnit("POST", order == NewOrder.Escort ? 1 : 2, FixVec2.CellCenter(16, 21), stats: Post);
        var heli = Spawn(world, 10, 20);
        Move(world, heli, 40, 20);
        var flight = new Flight(world, heli);
        flight.Until('c', (15, 20));
        flight.Step();
        world.Issue(order switch
        {
            NewOrder.Stop => new StopCommand(1, [heli.Id]),
            NewOrder.Land => new LandCommand(1, [heli.Id]),
            NewOrder.Attack => new AttackCommand(1, [heli.Id], target.Id),
            _ => new EscortCommand(1, [heli.Id], target.Id),
        });
        for (var tick = 0; tick < 6; tick++)
        {
            Assert.Equal((14, 20), heli.StepFrom);
            flight.Step();
        }

        Assert.Equal<char?>('E', flight.Staged);
        Assert.Equal((15, 20), heli.StepTo);
        for (var tick = 0; tick < 7; tick++)
        {
            Assert.Equal((SimWorld.CruiseBand, 640), (heli.AirBand, heli.AirHeight)); // a landing sinks over the centre only
            flight.Step();
        }

        Assert.Equal(FixVec2.CellCenter(15, 20), heli.Position);
    }

    [Fact]
    public void A_new_way_during_a_turn_on_the_spot_is_taken_up_after_its_45_degrees_and_nothing_is_reserved_until_the_start()
    {
        var world = World();
        var heli = Spawn(world, 30, 30, cost: 16);
        Move(world, heli, 20, 30); // behind it
        var flight = new Flight(world, heli);
        flight.Until('T', (30, 30));
        Assert.Equal(0, world.AirBandsAt(29, 30));
        Move(world, heli, 30, 40); // now south: 90° off as it faces, 45° once the segment is over
        for (var tick = 0; tick < 5; tick++)
        {
            flight.Step();
            Assert.True(heli.StepActive);
            Assert.Equal((30, 30), heli.StepTo);
            Assert.Equal(0, world.AirBandsAt(29, 30) | world.AirBandsAt(30, 31));
        }

        flight.Until('S', (30, 31));
        Assert.True((world.AirBandsAt(30, 31) & 1 << heli.AirBand) != 0);
        // Its turn goes on until it faces its way; then it starts straight.
        Assert.Matches("^T6 T6 S16:", flight.ToString());
    }

    [Fact]
    public void The_ground_moving_under_a_segment_changes_the_next_one_only()
    {
        var world = World();
        var heli = Spawn(world, 10, 20);
        Move(world, heli, 16, 20);
        var flight = new Flight(world, heli);
        flight.Until('c', (13, 20));
        flight.Segments.Clear();
        flight.Step();
        world.Heights = Terrain(_ => 100);
        flight.ToRest();
        // The crossing ends at the height it was staged for; 100 off, it stops and climbs: 21 × (20 + 1) / 64 ticks.
        Assert.Equal("E7:640/4 V6:740/4 S7:740/4 c7:740/4 c7:740/4 E7:740/4", flight.ToString());
    }

    [Fact]
    public void Bands_taken_over_the_next_cell_make_an_aircraft_under_way_stop_and_wait_for_them()
    {
        var world = World();
        var heli = Spawn(world, 10, 20);
        Move(world, heli, 16, 20);
        var flight = new Flight(world, heli);
        flight.Until('c', (13, 20));
        flight.Segments.Clear();
        // Five that cannot move take every band over the cell after the next.
        var wall = Enumerable.Range(0, 5).Select(_ => world.SpawnUnit("BALLOON", 1, FixVec2.CellCenter(14, 20), stats: Balloon)).ToList();
        for (var tick = 0; tick < 7 + 7 + 10; tick++)
            flight.Step();
        Assert.Equal("E7:640/4", flight.ToString());
        Assert.Equal(FixVec2.CellCenter(13, 20), heli.Position);
        Assert.True(heli.IsMoving); // it still wants to go on
        Assert.Equal(new[] { 1, 4, 7, 10, 13 }, wall.Select(u => u.AirBand).Order());
        foreach (var unit in wall)
            world.ScriptKillUnit(unit.Id);
        flight.ToRest();
        Assert.StartsWith("E7:640/4 S7:640/4 c7:640/4 ", flight.ToString());
        Assert.Equal((16, 20), heli.Position.Cell);
    }

    [Fact]
    public void A_building_rising_under_a_hovering_aircraft_is_left_by_a_climb_that_takes_its_time()
    {
        var world = World();
        var heli = Spawn(world, 13, 20);
        var flight = new Flight(world, heli);
        flight.Step();
        world.SpawnStructure("TOWER", 1, (13, 20), 0, Tower);
        flight.Step();
        Assert.Equal("V5:704/5", flight.ToString());
        for (var tick = 1; tick <= 5; tick++)
        {
            flight.Step();
            Assert.Equal(704 - 64 * (5 - tick) / 5, heli.AirHeight);
        }
    }

    [Fact]
    public void A_building_rising_under_a_segment_leaves_its_bands_until_it_ends()
    {
        var world = World();
        var heli = Spawn(world, 10, 20);
        Move(world, heli, 16, 20);
        var flight = new Flight(world, heli);
        flight.Until('c', (13, 20));
        flight.Segments.Clear();
        flight.Step();
        world.SpawnStructure("TOWER", 1, (13, 20), 0, Tower);
        for (var tick = 0; tick < 5; tick++)
        {
            flight.Step();
            Assert.Equal(SimWorld.CruiseBand, heli.AirBand);
            Assert.Equal(640, heli.AirHeight);
        }

        Assert.Equal(4, world.ClearanceAt(13, 20)); // the building has been there meanwhile
        flight.ToRest();
        Assert.StartsWith("E7:640/4 V5:704/5 S7:", flight.ToString());
        Assert.Equal((16, 20), heli.Position.Cell);
    }

    [Theory]
    [InlineData('S')]
    [InlineData('c')]
    [InlineData('E')]
    [InlineData('V')]
    [InlineData('T')]
    public void An_aircraft_handed_over_or_saved_in_the_middle_of_a_segment_finishes_it_alike(char kind)
    {
        Func<int, int> ground = x => x >= 16 ? 576 : 0;
        SimWorld Begun(out Unit unit, out Flight flight)
        {
            var world = World(ground);
            // V: over a cliff it cannot climb in time; T: it faces away.
            unit = Spawn(world, kind == 'V' ? 14 : 12, 20, kind switch { 'T' => 4 * Octant, 'S' => Octant, _ => 0 });
            if (kind == 'V')
                world.Heights = Terrain(_ => 300);
            Move(world, unit, 14, 20);
            flight = new Flight(world, unit);
            for (var i = 0; i < 200 && flight.Staged != kind; i++)
                flight.Step();
            Assert.Equal<char?>(kind, flight.Staged);
            flight.Step();
            if (kind != 'T')
                flight.Step(); // in the middle: a turn's segment has two ticks
            return world;
        }

        var world = Begun(out var heli, out _);
        var (copy, restored) = Restored(world, heli, kind == 'V' ? _ => 300 : ground);
        Assert.Equal(world.StateHash(), copy.StateHash());

        var handed = Begun(out var given, out _);
        var taken = handed.ScriptTransferUnit(given.Id, 2)!; // it is alive
        Assert.Equal((heli.Position, heli.AirHeight, heli.AirBand), (taken.Position, taken.AirHeight, taken.AirBand));
        var segment = true;
        for (var i = 0; i < 150; i++)
        {
            var staged = Segment();
            world.Step();
            copy.Step();
            handed.Step();
            Assert.Equal(world.StateHash(), copy.StateHash());
            Assert.Equal((heli.Position, heli.AirHeight), (restored.Position, restored.AirHeight));
            segment &= staged != null && Segment() == staged;
            if (segment)
                Assert.Equal((heli.Position, heli.AirHeight, heli.Heading), (taken.Position, taken.AirHeight, taken.Heading));
        }

        Assert.False(taken.StepActive); // it came to rest
        Assert.Equal(FixVec2.CellCenter(taken.Position.Cell.X, taken.Position.Cell.Y), taken.Position);

        // What stays the same from tick to tick of one segment: its kind, its cells and its length, and where a turn ends.
        (string Kind, string From, string To, string Length, string? Turn)? Segment() =>
            Activity(world, heli) is { Step: { } step } a && step.Split(',') is var f ? (f[7], f[0], f[2], f[4], a.Turn?.Split(',')[1]) : null;
    }

    [Fact]
    public void A_step_of_an_older_save_ends_at_the_centre_with_the_height_of_its_bands()
    {
        Func<int, int> slope = x => 64 * x;
        var world = World(slope);
        var heli = Spawn(world, 10, 20);
        Move(world, heli, 13, 20);
        world.Step();
        var (copy, unit) = Restored(world, heli, slope, (a, snapshot) =>
        {
            snapshot.Version = WorldSnapshot.AirSegmentsVersion - 1;
            a.Step = "10,20,11,20,448,224,4,0,0,0"; // half way from the centre of (10, 20) to that of (11, 20), 7 ticks in all
            a.Heights = null;
            snapshot.Entities.Single(e => e.Id == heli.Id).X = Fix.FromInt(11).Raw - 1;
        });
        int from = copy.AirGroundAt(10, 20) + 256, to = copy.AirGroundAt(11, 20) + 256;
        Assert.Equal(64, to - from);
        Assert.Equal(from + 32, unit.AirHeight);
        for (var tick = 0; tick < 4; tick++)
        {
            Assert.True(unit.StepActive);
            copy.Step();
        }

        Assert.Equal(to, unit.AirHeight);
        Assert.Equal(FixVec2.CellCenter(11, 20), unit.Position);
        var flight = new Flight(copy, unit);
        flight.ToRest();
        Assert.Equal((13, 20), unit.Position.Cell);
    }

    [Theory]
    [InlineData("20,20,20,20,448,448,4,4,0,0", true)] // a climb on the spot, over the centre
    [InlineData("20,20,21,20,448,448,4,4,0,0", false)] // of two cells
    [InlineData("20,20,20,20,448,448,4,5,0,0", false)] // no such kind
    [InlineData("20,20,21,20,448,448,4,1,2,0", true)] // a start 90° off
    [InlineData("20,20,21,20,448,448,4,1,3,0", false)] // 135° off
    [InlineData("20,20,21,20,448,448,4,1,0,1", false)] // begun by a push
    public void A_damaged_segment_of_an_aircraft_is_dropped(string step, bool kept)
    {
        var world = World();
        var heli = Spawn(world, 20, 20);
        world.Step();
        var (_, unit) = Restored(world, heli, edit: (a, _) => a.Step = step);
        Assert.Equal(kept, unit.StepActive);
        Assert.Equal((20, 20), unit.Position.Cell);
    }

    [Fact]
    public void A_climb_on_the_spot_is_no_segment_of_a_ground_unit()
    {
        var world = World();
        var tank = world.SpawnUnit("TANK", 1, FixVec2.CellCenter(20, 20), stats: Tank);
        world.Step();
        var snapshot = world.CaptureSnapshot();
        snapshot.Entities[0].Activity!.Step = "20,20,20,20,448,448,4,4,0,0"; // captured with the entity
        var copy = World();
        copy.ApplySnapshot(snapshot);
        Assert.False(copy.Units.Single(u => u.Id == tank.Id).IsAircraft);
        Assert.False(copy.Units.Single(u => u.Id == tank.Id).StepActive);
    }

    [Theory]
    [InlineData("1,2")]
    [InlineData("1,x,3")]
    [InlineData("-5,640,640")]
    [InlineData("640,640,2000000000")]
    public void Damaged_heights_are_those_of_the_band(string heights)
    {
        var world = World();
        var heli = Spawn(world, 20, 20);
        world.Step();
        var (_, unit) = Restored(world, heli, edit: (a, _) => a.Heights = heights);
        Assert.Equal(640, unit.AirHeight);
    }

    /// <summary>What takes milliseconds and is not done by then has no end.</summary>
    private static readonly TimeSpan EndlessAfter = TimeSpan.FromSeconds(20);

    /// <summary>
    /// Runs a load and its ticks on a thread the test waits for (<see cref="EndlessAfter"/>): a loop without an end fails the test instead of
    /// hanging the run. A thread of its own, as one of the pool may be long in coming while the other tests keep the pool busy.
    /// </summary>
    private static Task<T> OnItsOwnThread<T>(Func<T> run) =>
        Task.Factory.StartNew(run, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    [Theory]
    [InlineData(true, 2147483645)] // its window of 5 cells ends at int.MaxValue
    [InlineData(true, 2147483646)]
    [InlineData(true, int.MaxValue)]
    [InlineData(true, int.MinValue)]
    [InlineData(false, 2147483645)]
    [InlineData(false, 2147483646)]
    [InlineData(false, int.MaxValue)]
    [InlineData(false, int.MinValue)]
    public async Task A_cell_at_the_end_of_the_integers_in_a_save_ends_neither_the_load_nor_the_ticks_after_it(bool onX, int cell)
    {
        var world = World();
        var heli = Spawn(world, 20, 20);
        world.Step();
        var load = OnItsOwnThread(() =>
        {
            var (copy, unit) = Restored(world, heli, edit: (_, snapshot) =>
            {
                var entity = snapshot.Entities.Single(e => e.Id == heli.Id);
                if (onX)
                    entity.X = cell * 65536L + 32768;
                else
                    entity.Y = cell * 65536L + 32768;
            });
            for (var tick = 0; tick < 40; tick++)
                copy.Step();
            return unit;
        });
        Unit unit;
        try
        {
            unit = await load.WaitAsync(EndlessAfter);
        }
        catch (TimeoutException)
        {
            Assert.Fail("the load of the save, or the ticks after it, do not end");
            return;
        }

        Assert.Equal(cell, onX ? unit.Position.Cell.X : unit.Position.Cell.Y);
        Assert.Equal(640, unit.AirHeight); // outside the map the ground is the cell's own: flat here
    }

    /// <summary>
    /// Ways whose last waypoint is so far from the cell before it that an int cannot tell the distance: (cell the aircraft rests in, the
    /// cells of its way along the axis, the cell it ends in). In two of them the difference is int.MinValue, once wrapped and once exactly,
    /// whose absolute value throws; in two it wraps to one, as of neighbours.
    /// </summary>
    public static TheoryData<bool, int, string, int> WaysOverTheEdge()
    {
        var data = new TheoryData<bool, int, string, int>();
        foreach (var onX in new[] { true, false })
        {
            data.Add(onX, 10, "11,-2147483637", 11); // 11 - (-2147483637) = 2^31
            data.Add(onX, -1, "2147483647", -1); // -1 - 2147483647 = -2^31: no wrap, and the absolute value of it throws
            data.Add(onX, int.MaxValue, "-2147483648", int.MaxValue); // wraps to -1
            data.Add(onX, int.MinValue, "2147483647", int.MinValue); // wraps to 1
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(WaysOverTheEdge))]
    public async Task A_way_in_a_save_with_two_far_cells_in_a_row_is_followed_to_the_last_cell_next_to_the_one_before(bool onX, int start, string way, int end)
    {
        var world = World();
        var heli = Spawn(world, 20, 20);
        world.Step();
        var cells = way.Split(',').Select(n => int.Parse(n, CultureInfo.InvariantCulture)).ToArray();
        var path = string.Join(';', cells.Select(c => onX ? $"{c},20" : $"20,{c}"));
        var run = OnItsOwnThread(() =>
        {
            var (copy, unit) = Restored(world, heli, edit: (activity, snapshot) =>
            {
                var entity = snapshot.Entities.Single(e => e.Id == heli.Id);
                if (onX)
                    entity.X = start * 65536L + 32768;
                else
                    entity.Y = start * 65536L + 32768;
                activity.Order = (int)UnitOrder.Move;
                activity.Path = path;
                activity.PathIndex = 0;
            });
            Assert.Equal(path, Activity(copy, unit)!.Path); // the way was restored: the ticks have something to follow
            for (var tick = 0; tick < 200; tick++)
                copy.Step();
            return (copy, unit);
        });
        SimWorld copy;
        Unit unit;
        try
        {
            (copy, unit) = await run.WaitAsync(EndlessAfter);
        }
        catch (TimeoutException)
        {
            Assert.Fail("the load of the save, or the ticks after it, do not end");
            return;
        }

        var rests = onX ? (end, 20) : (20, end);
        Assert.Equal(rests, unit.Position.Cell);
        Assert.Equal(FixVec2.CellCenter(rests.Item1, rests.Item2), unit.Position);
        Assert.False(unit.StepActive);
        Assert.Null(Activity(copy, unit)!.Path); // the goal is off the map: planned again, it leaves no way
    }

    // ---------------------------------------------------------------- traffic, landing, cost

    [Fact]
    public void An_aircraft_waits_while_the_one_it_pushed_climbs_and_then_flies_below_it()
    {
        var world = World();
        var hovering = Spawn(world, 11, 20);
        var heli = Spawn(world, 10, 20);
        world.Step();
        Move(world, heli, 13, 20);
        var flight = new Flight(world, heli);
        var ticks = 0;
        for (; ticks < 60 && flight.Segments.Count == 0; ticks++)
        {
            flight.Step();
            Assert.Equal((10, 20), heli.Position.Cell);
        }

        Assert.True(hovering.AirBand > SimWorld.CruiseBand, $"never pushed: band {hovering.AirBand}");
        Assert.InRange(ticks, 2 * 5, 2 * 5 + 3); // two climbs of 5 ticks: far longer than the 3 ticks after which it would evade
        Assert.StartsWith("S7:", flight.ToString()); // straight on in a band next to its own, no change on the spot
    }

    [Fact]
    public void An_aircraft_that_cannot_be_pushed_is_passed_by_a_change_of_band_on_the_spot()
    {
        var world = World();
        var hovering = Spawn(world, 11, 20);
        var heli = Spawn(world, 10, 20);
        world.Step();
        Move(world, heli, 13, 20);
        var (copy, unit) = Restored(world, heli, edit: (_, snapshot) => snapshot.Entities.Single(e => e.Id == hovering.Id).Activity!.Disabled = 100_000); // captured with it
        Assert.True(copy.Units.Single(u => u.Id == hovering.Id).IsDisabled);
        Move(copy, unit, 13, 20);
        var flight = new Flight(copy, unit);
        var ordered = copy.Tick;
        flight.Until('V', (10, 20));
        Assert.Equal(3 + 1, copy.Tick - ordered); // it waits 3 ticks for the cell, and on the fourth changes its band
        for (var tick = 0; tick < 7; tick++)
        {
            Assert.Equal(0b1111_1000, copy.AirBandsAt(10, 20)); // from 4 to 6 and the ones next to them, until it is there
            flight.Step();
        }

        Assert.Equal<char?>('S', flight.Staged);
        flight.ToRest();
        // From band 4 to 6, from where 7 is one up: 21 × (24 + 1) / 64 ticks.
        Assert.StartsWith("V7:768/6 S7:800/7 ", flight.ToString());
        Assert.Equal(SimWorld.CruiseBand, copy.Units.Single(u => u.Id == hovering.Id).AirBand);
    }

    /// <summary>
    /// A flight east from (10, 20) in the cruising band, past aircraft that stay in a band for good (disabled: nothing pushes them) and
    /// buildings, on flat ground. <paramref name="held"/> is "cell@band" for each aircraft and <paramref name="buildings"/> "cell:clearance" for
    /// each building, the cell counted from the start (0 is its own); the goal is <paramref name="goal"/> cells on. Returns the chain of
    /// segments by kind and band.
    /// </summary>
    private static string FlyPast(string held, string buildings, int goal)
    {
        var world = World();
        var heli = Spawn(world, 10, 20);
        var others = held.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(h => h.Split('@').Select(int.Parse).ToArray())
            .Select(h => (Band: h[1], Unit: Spawn(world, 10 + h[0], 20))).ToList();
        world.Step();
        var (copy, unit) = Restored(world, heli, edit: (_, snapshot) =>
        {
            foreach (var (band, other) in others)
            {
                var activity = snapshot.Entities.Single(e => e.Id == other.Id).Activity!; // captured with the entity
                activity.Band = band;
                activity.Heights = $"{384 + 64 * band},{384 + 64 * band},{384 + 64 * band}"; // the smoothed ground of flat ground is 384
                activity.Disabled = 100_000;
            }
        });
        foreach (var building in buildings.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(b => b.Split(':').Select(int.Parse).ToArray()))
            copy.SpawnStructure("TOWER", 1, (10 + building[0], 20), 0, Building((byte)building[1])); // the copy's stats resolver knows no tower
        Move(copy, unit, 10 + goal, 20);
        var flight = new Flight(copy, unit);
        flight.ToRest();
        Assert.Equal((10 + goal, 20), unit.Position.Cell);
        // Where it rests off the cruising band it sinks back on the first tick its id gives: no part of the flight, the tick differs by row.
        return System.Text.RegularExpressions.Regex.Replace(flight.Chain(), @"( V/\d+)+$", "");
    }

    // The bands open over a cell are those whose three bands (the band and its neighbours) nothing holds: an aircraft in band b shuts b-2 to
    // b+2, a building of clearance k bands 0 to k. From cell to cell the band changes by one at most; where that does not reach a free band
    // the band changes on the spot, over the aircraft's own cell first, then over the cell before the one that cannot be reached, and
    // where that does not help over the cell before that. The band to enter the cell in is that of the shortest change to a band the next cell
    // can be reached from, upwards first; the one to leave the own cell in is the nearest to the aircraft's band.
    [Theory]
    // Over its own cell it can only sink (one holds 7), cell 2 is under a building that shuts 0 to 6: it enters cell 1 in 5, the nearest
    // band to 7 it reaches, stops there, rises to 6 on the spot and enters cell 2 in 7. Over cell 1 only the change helps, so it is made there.
    [InlineData("0@7", "2:6", 3, "S/5 E/5 V/6 S/7 c/6 E/6")]
    // Cell 1 is shut for 7 to 11 (one holds 9) and cell 3 for all but band 9 (a building to 8, one holds 12). It rises on the spot to 5
    // first and enters cell 1 in 6; over cell 2 the bands 0 to 7 and 11 to 14 can be had, 7 to 8 (one up) and 11 to 10 (one down) lead
    // on: of the equal changes the upward one wins, so it enters cell 2 in 7, not in 11.
    [InlineData("1@9 3@12", "3:8", 4, "V/5 S/6 c/7 E/7 V/8 S/9 c/8 E/8")]
    // Over cell 2 (one holds 10, shutting 8 to 12) the building's cell 3 (shut to 8) cannot be reached by a change either: only the change
    // over cell 1, two cells before it, helps, and cell 1 is entered in 5.
    [InlineData("0@7 2@10", "3:8", 4, "S/5 E/5 V/12 S/13 c/12 c/11 E/11")]
    // Over its own cell it may move anywhere: from 4 to the band nearest its own that leads on, 3 (cell 1 shuts 3 to 7, cell 2 is reached
    // from 2), not the lowest.
    [InlineData("1@5", "", 3, "V/3 S/2 c/3 c/4 E/4")]
    // Cell 1 is open in 0 to 4 and 14 (held: 7 and 11), cell 2 in 0 and 6 to 14 (held: 3), cell 3 in 5 alone (a building to 4, held: 8 and
    // 13). Over cell 2 it has to get to 6: from 0 that is the shorter change, but through the held band, so it enters the cell in 13.
    [InlineData("1@7 1@11 2@3 3@8 3@13", "3:4", 4, "V/13 S/14 c/13 E/13 V/6 S/5 c/4 E/4")]
    public void A_band_that_has_to_change_on_the_way_changes_over_the_cell_where_it_helps_by_the_shortest_change(string held, string buildings, int goal, string expected) =>
        Assert.Equal(expected, FlyPast(held, buildings, goal));

    [Fact]
    public void Aircraft_over_hills_keep_their_bands_apart()
    {
        var world = World(x => x / 4 % 2 * 400);
        var fleet = Enumerable.Range(0, 10).Select(i => Spawn(world, i < 5 ? 8 + i : 48 - i, 20 + i % 2)).ToList();
        for (var i = 0; i < fleet.Count; i++)
            Move(world, fleet[i], i < 5 ? 44 - i : 8 + i, 20 + (i + 1) % 2);
        var together = 0;
        for (var tick = 0; tick < 3000 && (tick < 2 || fleet.Any(u => u.IsMoving)); tick++)
        {
            world.Step();
            together += AirBandTests.AssertSeparated(world);
        }

        Assert.True(together > 0, "no two aircraft were ever above one cell");
        Assert.DoesNotContain(fleet, u => u.IsMoving);
    }

    [Fact]
    public void Taking_off_below_a_hovering_aircraft_it_climbs_only_into_bands_that_are_free()
    {
        var world = World();
        var heli = Spawn(world, 20, 20);
        world.Step();
        world.Issue(new LandCommand(1, [heli.Id]));
        for (var tick = 0; tick < 100 && !heli.IsGrounded; tick++)
            world.Step();
        Assert.Equal(0, heli.AirHeight); // on the ground
        var hovering = Spawn(world, 20, 20);
        world.Step();
        Move(world, heli, 26, 20);
        var both = 0;
        for (var tick = 0; tick < 400 && (tick < 2 || heli.Position.Cell != (26, 20) || heli.IsMoving); tick++)
        {
            world.Step();
            both += AirBandTests.AssertSeparated(world);
            if (heli.AirPhase == AirPhase.Climbing)
                Assert.Equal(384 + 64 * heli.AirBand, heli.AirHeight);
        }

        Assert.True(both > 0);
        Assert.Equal((26, 20), heli.Position.Cell);
        Assert.Equal((20, 20), hovering.Position.Cell);
    }

    /// <summary>Whether the bands an aircraft holds above a cell reach into the ones a building's clearance takes.</summary>
    private static bool InClearance(Unit unit, (int X, int Y) cell, int clearance) => unit.AirBandsAbove(cell).Low - 1 < clearance;

    public static TheoryData<int> Phases() => new(Enumerable.Range(0, SimWorld.TicksPerSecond));

    [Theory]
    [MemberData(nameof(Phases))]
    public void Three_aircraft_stacked_under_a_rising_building_all_get_out_of_it_and_stay_out(int phase)
    {
        // An aircraft sinks back towards its cruising band on its own tick of the second ((tick + id) % 20), so the phase of the building's
        // start against it is every one of the twenty: no sinking aircraft may take the room the lowest needs again.
        var world = World();
        var fleet = Enumerable.Range(0, 3).Select(_ => Spawn(world, 13, 20, cost: 20)).ToList();
        for (var tick = 0; tick <= phase; tick++)
            world.Step();
        Assert.Equal(new[] { 1, 4, 7 }, fleet.Select(u => u.AirBand).Order());
        world.SpawnStructure("TOWER", 1, (13, 20), 0, Tower);
        var outAt = -1;
        for (var tick = 0; tick < 600; tick++)
        {
            world.Step();
            AirBandTests.AssertSeparated(world);
            if (fleet.Any(u => InClearance(u, (13, 20), 4)))
                Assert.True(outAt < 0, $"tick {tick}: out of the building since tick {outAt}, back in with bands {string.Join(' ', fleet.Select(u => u.AirBand))}");
            else if (outAt < 0)
                outAt = tick;
        }

        Assert.True(outAt >= 0, $"still in the building after 600 ticks: bands {string.Join(' ', fleet.Select(u => u.AirBand))}");
        Assert.DoesNotContain(fleet, u => u.StepActive); // and no one bobs: they are at rest again
    }

    /// <summary>Ground units that only take ids: an idle aircraft sinks on the tick of the second its id gives, so the ids set the phases.</summary>
    private static void SkipIds(SimWorld world, int count)
    {
        for (var i = 0; i < count; i++)
            world.SpawnUnit("POST", 1, FixVec2.CellCenter(40 + i % 20, 40 + i / 20), stats: Post);
    }

    [Theory]
    [MemberData(nameof(Phases))]
    public void An_aircraft_ordered_past_idle_ones_over_a_building_gets_past_them(int phase)
    {
        // The three idle aircraft over the building (clearance 3) hold the bands 4, 7 and 10 and have to be pushed up to 7, 10 and 13
        // for it to pass in band 4. A pushed one that sinks back before it has passed takes the room again; with the ids as they are
        // that gives the order up (100 ticks of waiting) in 17 of the 20 phases.
        var world = World();
        world.SpawnStructure("TOWER", 1, (13, 20), 0, Building(3));
        var idle = new List<Unit> { Spawn(world, 13, 20, cost: 10) };
        SkipIds(world, 4);
        idle.Add(Spawn(world, 13, 20, cost: 10));
        SkipIds(world, 3);
        idle.Add(Spawn(world, 13, 20, cost: 10));
        var heli = Spawn(world, 12, 20);
        for (var tick = 0; tick <= phase; tick++)
            world.Step();
        Assert.Equal(new[] { 4, 7, 10 }, idle.Select(u => u.AirBand).Order());
        Move(world, heli, 16, 20);
        var ticks = 0;
        for (; ticks < 600 && (heli.IsMoving || heli.Position.Cell != (16, 20)); ticks++)
        {
            world.Step();
            AirBandTests.AssertSeparated(world);
            Assert.True(heli.IsMoving || heli.Position.Cell == (16, 20), $"tick {ticks}: gave its order up at {heli.Position.Cell}");
        }

        Assert.Equal((16, 20), heli.Position.Cell);
    }

    /// <summary>The take-offs under three idle aircraft: the delay of every aircraft and the ids skipped between the idle ones, in every phase.</summary>
    public static TheoryData<int, int, int, int> TakeOffs()
    {
        var data = new TheoryData<int, int, int, int>();
        foreach (var (cost, first, second) in new[] { (14, 0, 0), (10, 18, 17) })
        {
            for (var phase = 0; phase < SimWorld.TicksPerSecond; phase++)
                data.Add(cost, first, second, phase);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(TakeOffs))]
    public void A_landed_aircraft_takes_off_below_three_idle_ones_and_flies_on(int cost, int first, int second, int phase)
    {
        // Under three idle aircraft that it pushes up band by band the one that takes off waits for the room: spinning up (its rotor,
        // then the retries) and climbing. An idle one that sinks back meanwhile takes the room again, and the take-off never ends: with a
        // delay of 14 that happens while it spins up in the phases 6 and 16, with a delay of 10 and 18 and 17 ids skipped while it climbs
        // in the phases 0 to 3, 9, 11, 13 and 19.
        var world = World();
        var heli = Spawn(world, 20, 20, cost: cost);
        world.Step();
        world.Issue(new LandCommand(1, [heli.Id]));
        for (var tick = 0; tick < 100 && !heli.IsGrounded; tick++)
            world.Step();
        Assert.True(heli.IsGrounded);
        var idle = new List<Unit> { Spawn(world, 20, 20, cost: cost) };
        SkipIds(world, first);
        idle.Add(Spawn(world, 20, 20, cost: cost));
        SkipIds(world, second);
        idle.Add(Spawn(world, 20, 20, cost: cost));
        for (var tick = 0; tick <= phase; tick++)
            world.Step();
        Assert.Equal(new[] { 1, 4, 7 }, idle.Select(u => u.AirBand).Order()); // one of them right above the landed one
        Move(world, heli, 26, 20);
        var ticks = 0;
        for (; ticks < 800 && (heli.IsMoving || heli.Position.Cell != (26, 20)); ticks++)
        {
            world.Step();
            if (!heli.IsGrounded && heli.AirPhase != AirPhase.SpinningUp)
                AirBandTests.AssertSeparated(world);
        }

        Assert.Equal((26, 20), heli.Position.Cell);
    }

    [Theory]
    [InlineData(1)] // 45° off its heading
    [InlineData(2)] // 90° off
    public void An_aircraft_that_turned_on_the_spot_starts_along_a_curve_later_as_one_restored_at_rest_does(int off)
    {
        var world = World();
        var heli = Spawn(world, 30, 20); // facing east
        Move(world, heli, 28, 20); // behind it: it turns on the spot, four times 45°, and flies west
        var flown = new Flight(world, heli);
        flown.ToRest();
        Assert.Matches(@"^(T\d+ ){4}S", flown.ToString());
        var (copy, restored) = Restored(world, heli);
        Assert.Equal(world.StateHash(), copy.StateHash());
        var (x, y) = Towards(4 + off, 1); // from facing west, 45° or 90° to the north
        Move(world, heli, 28 + x, 20 + y);
        Move(copy, restored, 28 + x, 20 + y);
        var live = new Flight(world, heli);
        var fresh = new Flight(copy, restored);
        for (var tick = 0; tick < 60; tick++)
        {
            live.Step();
            fresh.Step();
            Assert.Equal(world.StateHash(), copy.StateHash());
        }

        Assert.False(heli.IsMoving);
        Assert.Matches(@"^S\d+:\d+/4 ", live.ToString()); // a start along a curve, no turn on the spot before it
        Assert.Equal(fresh.ToString(), live.ToString());
        Assert.Equal((28 + x, 20 + y), heli.Position.Cell);
    }

    [Fact]
    public void A_new_way_ordered_on_the_tick_after_a_start_is_staged_leaves_the_start_to_run_out()
    {
        var world = World();
        var heli = Spawn(world, 30, 30); // facing east
        Move(world, heli, 36, 30);
        var flight = new Flight(world, heli);
        flight.Until('S', (31, 30));
        Assert.Equal(FixVec2.CellCenter(30, 30), heli.Position); // staged, not yet under way
        Move(world, heli, 30, 24); // north, 90° off: its first cell from the centre is not the one the start goes to
        flight.Step();
        Assert.Null(flight.Staged); // no other segment was staged: the start goes on to the entry point of its cell
        Assert.True(heli.StepActive);
        Assert.Equal(((30, 30), (31, 30)), (heli.StepFrom, heli.StepTo));
        flight.ToRest();
        Assert.Equal((30, 24), heli.Position.Cell);
    }

    // ---------------------------------------------------------------- further rules of the segments

    [Fact]
    public void An_aircraft_disabled_on_a_segment_stands_still_on_it_holding_its_bands_and_flies_it_on_when_repaired()
    {
        // As a ground unit that is hit on its step: the segment is not advanced while the electronics are down, the unit keeps its cells
        // (here the bands over them) and goes on from where it stood once they are sound.
        var world = World();
        var heli = Spawn(world, 10, 20);
        Move(world, heli, 16, 20);
        var flight = new Flight(world, heli);
        flight.Until('c', (13, 20));
        flight.Step();
        flight.Step();
        var (copy, unit) = Restored(world, heli, edit: (a, _) => a.Disabled = Unit.DefaultDisableResist + 20); // sound again after 20 ticks
        Assert.True(unit.IsDisabled);
        Assert.True(unit.StepActive);
        // An aircraft on a segment is captured with it, here and in the loop.
        var stood = (unit.Position, unit.AirHeight, Activity(copy, unit)!.Step, copy.AirBandsAt(12, 20), copy.AirBandsAt(13, 20));
        Assert.NotEqual(0, stood.Item4 & stood.Item5); // both cells of the crossing hold its bands (a crossing in band 4 holds 3 to 5)
        for (var tick = 0; tick < 15; tick++)
        {
            copy.Step();
            Assert.True(unit.IsDisabled);
            Assert.Equal(stood, (unit.Position, unit.AirHeight, Activity(copy, unit)!.Step, copy.AirBandsAt(12, 20), copy.AirBandsAt(13, 20)));
        }

        // The rest of its flight is that of one that was not hit, 20 ticks later.
        flight.Segments.Clear();
        flight.ToRest();
        var resumed = new Flight(copy, unit);
        resumed.ToRest();
        Assert.Equal(flight.ToString(), resumed.ToString());
        Assert.Equal((16, 20), unit.Position.Cell);
    }

    [Fact]
    public void A_push_that_meets_an_aircraft_above_that_cannot_move_raises_nobody_and_the_pusher_gets_past_by_a_change_of_band()
    {
        var world = World();
        var below = Spawn(world, 11, 20);
        var above = Spawn(world, 11, 20); // set apart from the first: bands 4 and 7
        var heli = Spawn(world, 10, 20);
        world.Step();
        Assert.Equal(new[] { 4, 7 }, new[] { below.AirBand, above.AirBand }.Order());
        var (copy, unit) = Restored(world, heli, edit: (_, snapshot) => snapshot.Entities.Single(e => e.Id == above.Id).Activity!.Disabled = 100_000); // captured with it
        var pushed = copy.Units.Single(u => u.Id == below.Id);
        Move(copy, unit, 13, 20);
        var flight = new Flight(copy, unit);
        // Raising the one in 4 needs the room of the one in 7, which cannot move: no one is raised, and after the wait it changes band.
        flight.Until('V', (10, 20));
        Assert.Equal(SimWorld.CruiseBand, pushed.AirBand);
        flight.ToRest();
        Assert.Equal((13, 20), unit.Position.Cell);
        Assert.Equal(SimWorld.CruiseBand, pushed.AirBand);
    }

    [Fact]
    public void A_disabled_hovering_aircraft_keeps_its_height_while_the_ground_moves_and_corrects_it_when_repaired()
    {
        var world = World(_ => 200);
        var heli = Spawn(world, 20, 20);
        world.Step();
        var (copy, unit) = Restored(world, heli, _ => 264, (a, _) => a.Disabled = 100_000); // the ground 64 higher than it was
        var flight = new Flight(copy, unit);
        for (var tick = 0; tick < 30; tick++)
            flight.Step();
        Assert.Empty(flight.Segments);
        Assert.Equal(840, unit.AirHeight);
        var (repaired, sound) = Restored(copy, unit, _ => 264, (a, _) => a.Disabled = 0);
        var climb = new Flight(repaired, sound);
        for (var tick = 0; tick < 20; tick++)
            climb.Step();
        Assert.Equal("V5:904/4", climb.ToString()); // as the aircraft of the theory above that was not disabled
        Assert.Equal(904, sound.AirHeight);
    }

    [Fact]
    public void An_aircraft_sinking_to_land_is_not_held_to_the_height_of_its_band_by_the_rule_of_one_that_flies()
    {
        var world = World();
        var heli = Spawn(world, 20, 20);
        world.Step();
        world.Issue(new LandCommand(1, [heli.Id]));
        for (var tick = 0; tick < 100 && heli.AirBand == SimWorld.CruiseBand; tick++)
            world.Step();
        Assert.Equal(AirPhase.Descending, heli.AirPhase);
        Assert.True(heli.AirBand < SimWorld.CruiseBand);
        world.Heights = Terrain(_ => 100); // the next band is a few ticks away: until then it is not taken for 100 off its height
        for (var tick = 0; tick < 4; tick++)
        {
            world.Step();
            Assert.False(heli.StepActive);
        }
    }

    [Fact]
    public void An_aircraft_has_the_height_of_its_band_after_every_band_of_its_landing()
    {
        var world = World();
        var heli = Spawn(world, 20, 20);
        world.Step();
        world.Issue(new LandCommand(1, [heli.Id]));
        var bands = new HashSet<int>();
        for (var tick = 0; tick < 200 && !heli.IsGrounded; tick++)
        {
            world.Step();
            if (heli.AirPhase != AirPhase.Descending)
                continue;
            bands.Add(heli.AirBand);
            Assert.Equal(384 + 64 * heli.AirBand, heli.AirHeight);
        }

        Assert.True(heli.IsGrounded);
        Assert.Equal(new[] { 0, 1, 2, 3 }, bands.Order()); // every band it sank into, the first from the cruising band 4 included
        Assert.Equal(0, heli.AirHeight); // the ground
    }

    /// <summary>
    /// The world with two aircraft landed, loaded from its snapshot: without an <paramref name="edit"/> the second is found on the first
    /// one's cell, with one it stays on its own and only the edit is made.
    /// </summary>
    private static (SimWorld World, Unit First, Unit Second) LandedTogether(Action<EntityActivity>? edit = null)
    {
        var world = World();
        var first = Spawn(world, 21, 20);
        var second = Spawn(world, 20, 20);
        world.Step();
        world.Issue(new LandCommand(1, [first.Id, second.Id]));
        for (var tick = 0; tick < 200 && !(first.IsGrounded && second.IsGrounded); tick++)
            world.Step();
        Assert.True(first.IsGrounded && second.IsGrounded);
        Assert.Equal(0, second.AirHeight);
        var (copy, unit) = Restored(world, second, edit: (a, snapshot) =>
        {
            edit?.Invoke(a);
            if (edit == null)
                snapshot.Entities.Single(e => e.Id == second.Id).X = first.Position.X.Raw; // on the cell of the first
        });
        return (copy, copy.Units.Single(u => u.Id == first.Id), unit);
    }

    [Fact]
    public void A_landed_aircraft_found_on_a_cell_another_holds_lifts_off_with_the_height_of_band_0_over_it()
    {
        var (_, _, second) = LandedTogether();
        Assert.Equal(AirPhase.Climbing, second.AirPhase);
        Assert.Equal(384, second.AirHeight); // not the ground's 0
    }

    [Fact]
    public void A_landed_aircraft_whose_step_leads_into_a_cell_another_holds_stays_on_the_ground_without_the_step()
    {
        // The save says it starts into the cell of the one that is landed there (an edited save): it stays, on the ground.
        var (_, first, second) = LandedTogether(a =>
        {
            a.Step = "20,20,21,20,448,448,0,1,0,0";
            a.Heights = "999,999,999";
        });
        Assert.Equal((21, 20), first.Position.Cell);
        Assert.False(second.StepActive);
        Assert.Equal(AirPhase.Grounded, second.AirPhase);
        Assert.Equal(0, second.AirHeight);
    }

    [Fact]
    public void An_aircraft_off_the_ground_tries_to_turn_its_hull_to_a_point_it_fires_at_while_it_climbs_on_the_spot()
    {
        var narrow = new WeaponStats { Id = "NARROW", Range = Fix.FromInt(8), Damage = 1, ShootDelay = 20, YawHalfRange = 1000 };
        var stats = new UnitStats { MaxHp = 100, Speed = Fix.FromRatio(20, 7), MoveDelay = 7, Movement = MovementClass.Air, TurnRate = 65536, SightRadius = 10, Weapons = [narrow] };
        var world = World();
        var heli = world.SpawnUnit("HELI", 1, FixVec2.CellCenter(13, 20), 0, stats);
        world.Step();
        world.SpawnStructure("TOWER", 1, (13, 20), 0, Tower);
        world.Step();
        Assert.True(heli.StepActive); // the climb out of the building's bands
        Assert.Equal((int)StepKind.Vertical, Numbers(Activity(world, heli)!.Step!)[7]); // the activity of an aircraft with a segment carries it
        world.Issue(new FireAtPointCommand(1, [heli.Id], 9, 20)); // behind it: its gun cannot turn so far
        for (var tick = 0; tick < 3; tick++)
            world.Step();
        Assert.True(heli.StepActive);
        Assert.NotEqual(0, heli.Heading);
    }

    [Theory]
    [InlineData(0)] // the height it has
    [InlineData(1)] // the one the segment began at
    [InlineData(2)] // the one it goes to
    public void Two_worlds_that_differ_in_one_height_of_a_segment_under_way_differ_in_their_state_hash(int which)
    {
        var world = World();
        var heli = Spawn(world, 10, 20);
        Move(world, heli, 16, 20);
        var flight = new Flight(world, heli);
        flight.Until('c', (13, 20));
        flight.Step();
        Assert.Equal(world.StateHash(), Restored(world, heli).World.StateHash());
        var other = Restored(world, heli, edit: (a, _) =>
        {
            var heights = Numbers(a.Heights!); // an aircraft's snapshot has them
            heights[which]++;
            a.Heights = string.Join(',', heights);
        }).World;
        Assert.NotEqual(world.StateHash(), other.StateHash());
    }

    [Fact]
    public void A_climb_on_the_spot_saved_off_the_centre_of_its_cell_is_dropped()
    {
        var world = World();
        var heli = Spawn(world, 20, 20);
        world.Step();
        var (_, unit) = Restored(world, heli, edit: (a, snapshot) =>
        {
            a.Step = "20,20,20,20,448,448,4,4,0,0";
            snapshot.Entities.Single(e => e.Id == heli.Id).X += 1; // a hair off the centre
        });
        Assert.False(unit.StepActive);
        Assert.Equal(FixVec2.CellCenter(20, 20), unit.Position); // set down on the centre
    }

    [Fact]
    public void A_saved_aircraft_segment_longer_than_the_longest_step_of_a_ground_unit_keeps_its_length()
    {
        var world = World();
        var heli = Spawn(world, 20, 20);
        world.Step();
        var (copy, unit) = Restored(world, heli, edit: (a, _) => a.Step = "20,20,21,20,192000,192000,4,1,0,0"); // 3000 ticks, more than 1625
        Assert.True(unit.StepActive);
        Assert.Equal(192000, Numbers(Activity(copy, unit)!.Step!)[4]); // an aircraft with an active segment is captured with it
    }

    [Fact]
    public void An_aircraft_of_a_save_from_before_the_flight_segments_flies_above_the_bridge_deck_it_is_over()
    {
        var piece = new UnitStats { MaxHp = 100, Speed = Fix.Zero, Structure = new StructureStats(), Works = WorksKind.Bridge };
        var world = World();
        var heli = Spawn(world, 20, 20);
        var deck = world.SpawnStructure("BRIDGE", 1, (20, 20), 0, piece);
        world.Step();
        var snapshot = JsonSerializer.Deserialize<WorldSnapshot>(JsonSerializer.Serialize(world.CaptureSnapshot()))!; // the text was just written
        snapshot.Version = WorldSnapshot.AirSegmentsVersion - 1;
        snapshot.Entities.Single(e => e.Id == heli.Id).Activity!.Heights = null; // captured with the entity; an older save has none
        var index = snapshot.Entities.FindIndex(e => e.Id == deck.Id);
        snapshot.BridgePieces = [[index, 700, NavGrid.EndNone]];
        snapshot.BridgeDecks = [[index]];
        var copy = World();
        var resolve = copy.StatsResolver!; // set by World()
        copy.StatsResolver = type => type == "BRIDGE" ? piece : resolve(type);
        copy.ApplySnapshot(snapshot);
        Assert.Equal(384 + 700 - 96, copy.AirGroundAt(20, 20)); // the deck is there
        Assert.Equal(384 + 700 - 96 + 64 * SimWorld.CruiseBand, copy.Units.Single(u => u.Id == heli.Id).AirHeight);
    }

    [Fact]
    public void A_flight_over_hills_allocates_nothing()
    {
        var world = World(x => x / 4 % 2 * 400);
        var heli = world.SpawnUnit("SUPPLIER", 1, FixVec2.CellCenter(6, 20), stats: new UnitStats { MaxHp = 100, Speed = Fix.FromInt(3), MoveDelay = 7, Movement = MovementClass.Air });
        // Once there and back, so that every buffer has its size.
        Move(world, heli, 58, 20);
        for (var tick = 0; tick < 1500; tick++)
            world.Step();
        Move(world, heli, 6, 20);
        for (var tick = 0; tick < 1500; tick++)
            world.Step();
        Assert.Equal((6, 20), heli.Position.Cell);
        Move(world, heli, 58, 20);
        world.Step();
        world.Step();
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var tick = 0; tick < 200; tick++)
            world.Step();
        var flown = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(heli.StepActive); // under way all the time
        for (var tick = 0; tick < 1500; tick++)
            world.Step();
        Assert.False(heli.IsMoving);
        before = GC.GetAllocatedBytesForCurrentThread();
        for (var tick = 0; tick < 200; tick++)
            world.Step();
        var hovered = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(hovered, flown); // what 200 ticks of the world allocate without a flight
    }
}
