using System.Text.Json;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;
using Xunit;

namespace Earth2150.Simulation.Tests;

/// <summary>Radars, detectors, screamers and shadow generators (SimWorld.Stealth).</summary>
public class StealthTests
{
    private static WeaponStats Gun() => new() { Id = "GUN", Range = Fix.FromInt(6), Damage = 50, ShootDelay = 10, ShieldPiercing = true };

    private static UnitStats Tank(bool armed = false) => new()
    {
        MaxHp = 1000, Speed = Fix.FromInt(2), SightRadius = 8, Weapons = armed ? [Gun()] : [],
    };

    /// <summary>A vehicle with look-around equipment (detect, jam, shadow reach in blocks of 4 × 4 cells).</summary>
    private static UnitStats Carrier(int detect = 0, int jam = 0, int shadow = 0) => new()
    {
        MaxHp = 600, Speed = Fix.FromInt(2), SightRadius = 8, Sensor = new SensorStats(detect, jam, shadow),
    };

    /// <summary>The shadow tower UCSBSH with UCSSHADOW1 (shadow reach 1).</summary>
    private static UnitStats ShadowTower() => new()
    {
        MaxHp = 900, Speed = Fix.Zero, SightRadius = 8, Sensor = new SensorStats(0, 0, 1), Structure = new StructureStats(),
    };

    private static SimWorld World() => new(new NavGrid(64, 64), seed: 7);

    private static void Run(SimWorld world, int ticks)
    {
        for (var i = 0; i < ticks; i++)
            world.Step();
    }

    [Fact]
    public void Equipment_masks_map_to_the_roles()
    {
        Assert.Equal(new SensorStats(3, 0, 0), SensorStats.Of(2, 3)); // EDRADAR1
        Assert.Equal(new SensorStats(2, 2, 0), SensorStats.Of(6, 2)); // EDSCREAMER2: radar and screamer
        Assert.Equal(new SensorStats(0, 0, 1), SensorStats.Of(8, 1)); // UCSSHADOW1, UCSWSH1
        Assert.Equal(new SensorStats(1, 0, 0), SensorStats.Of(2, 1)); // LCSOB1, UCSRADAR1
        Assert.Null(SensorStats.Of(1, 2)); // banners
        Assert.Null(SensorStats.Of(16, 1)); // regenerators
        Assert.Null(SensorStats.Of(32, 1)); // shield chargers
        Assert.Equal(new SensorStats(5, 1, 2), SensorStats.Combine(new SensorStats(5, 0, 0), new SensorStats(0, 1, 2)));
    }

    [Fact]
    public void A_shadowed_vehicle_is_invisible_and_untouched_until_an_enemy_detector_comes()
    {
        var world = World();
        world.SpawnUnit("UCSWSH", 1, FixVec2.CellCenter(16, 16), stats: Carrier(shadow: 2));
        var hidden = world.SpawnUnit("TANK", 1, FixVec2.CellCenter(18, 16), stats: Tank());
        Run(world, 1); // tick 0: the shadow generator looks around
        var enemy = world.SpawnUnit("TANK", 2, FixVec2.CellCenter(21, 16), stats: Tank(armed: true));
        Run(world, SimWorld.VisionInterval);

        Assert.True(world.IsCellVisible(2, 18, 16)); // the cell is in the enemy's sight...
        Assert.False(world.IsVisibleTo(2, hidden)); // ...but the vehicle is hidden there
        Assert.True(world.IsHiddenFrom(2, hidden));
        Assert.True(world.IsVisibleTo(1, hidden));
        Assert.True(world.IsCloaked(hidden));
        Run(world, 60);
        Assert.Equal(hidden.Stats.MaxHp, hidden.Hp); // the enemy never fires at what it cannot see

        // An enemy detector (LCSOB2: reach 2) drives up: at its next look the vehicle shows and is shot at.
        world.SpawnUnit("LCSOB", 2, FixVec2.CellCenter(20, 18), stats: Carrier(detect: 2));
        Run(world, SimWorld.LookRoundInterval * 2);
        Assert.True(world.IsVisibleTo(2, hidden));
        Assert.False(world.IsHiddenFrom(2, hidden));
        Assert.False(world.IsCloaked(hidden)); // its owner sees that an enemy detects it
        Run(world, 60);
        Assert.True(hidden.Hp < hidden.Stats.MaxHp);
        Assert.True(enemy.IsAlive);
    }

    [Fact]
    public void Shadows_hide_own_and_allied_vehicles_from_everybody_else_but_not_buildings()
    {
        var world = World();
        world.Scripting.SetRelation(1, 3, Scripting.Relation.Ally);
        world.Scripting.SetRelation(3, 1, Scripting.Relation.Ally);
        world.SpawnStructure("UCSBSH", 1, (16, 16), 0, ShadowTower(), [(16, 16)]);
        var own = world.SpawnUnit("TANK", 1, FixVec2.CellCenter(17, 17), stats: Tank());
        var allied = world.SpawnUnit("TANK", 3, FixVec2.CellCenter(15, 17), stats: Tank());
        var foreign = world.SpawnUnit("TANK", 2, FixVec2.CellCenter(16, 18), stats: Tank()); // an enemy standing in the shadow
        var depot = world.SpawnStructure("DEPOT", 1, (17, 15), 0, new UnitStats { MaxHp = 500, Speed = Fix.Zero, Structure = new StructureStats() }, [(17, 15)]);
        Run(world, 1);

        Assert.False(world.IsVisibleTo(2, own));
        Assert.False(world.IsVisibleTo(2, allied));
        Assert.True(world.IsVisibleTo(3, own)); // allies see each other
        Assert.True(world.IsVisibleTo(1, allied));
        Assert.True(world.IsVisibleTo(1, foreign)); // the enemy's vehicle is not hidden by somebody else's shadow
        Assert.True(world.IsVisibleTo(2, depot)); // buildings are never hidden, the tower itself neither
        Assert.Equal(0, depot.HiddenFrom);
    }

    [Theory]
    [InlineData(19, 16, true)] // block (4, 4): the tower's own block
    [InlineData(23, 16, true)] // block (5, 4): offset 1
    [InlineData(24, 16, false)] // block (6, 4): offset 2
    [InlineData(20, 20, false)] // block (5, 5): the corner is outside a disc of 1
    public void Shadow_reach_is_a_disc_of_four_cell_blocks(int x, int y, bool hidden)
    {
        var world = World();
        world.SpawnStructure("UCSBSH", 1, (16, 16), 0, ShadowTower(), [(16, 16)]);
        var unit = world.SpawnUnit("TANK", 1, FixVec2.CellCenter(x, y), stats: Tank());
        world.SpawnUnit("TANK", 2, FixVec2.CellCenter(x + 3, y), stats: Tank());
        Run(world, 1);
        Assert.Equal(hidden, world.IsHiddenFrom(2, unit));
        Assert.Equal(!hidden, world.IsVisibleTo(2, unit));
    }

    [Fact]
    public void A_mark_lasts_until_the_second_look_after_the_generator_is_gone()
    {
        var world = World();
        var generator = world.SpawnUnit("UCSWSH", 1, FixVec2.CellCenter(16, 16), stats: Carrier(shadow: 1));
        var unit = world.SpawnUnit("TANK", 1, FixVec2.CellCenter(17, 16), stats: Tank());
        world.SpawnUnit("TANK", 2, FixVec2.CellCenter(20, 16), stats: Tank());
        Run(world, 1);
        Assert.True(world.IsHiddenFrom(2, unit));
        world.ScriptKillUnit(generator.Id);
        Run(world, SimWorld.LookRoundInterval); // tick 21: the last window still counts
        Assert.True(world.IsHiddenFrom(2, unit));
        Run(world, SimWorld.LookRoundInterval); // tick 42: gone
        Assert.False(world.IsHiddenFrom(2, unit));
        Assert.True(world.IsVisibleTo(2, unit));
    }

    [Fact]
    public void A_detector_reveals_to_its_allies_and_sees_without_sight()
    {
        var world = World();
        world.Scripting.SetRelation(2, 3, Scripting.Relation.Ally);
        world.Scripting.SetRelation(3, 2, Scripting.Relation.Ally);
        world.SpawnUnit("UCSWSH", 1, FixVec2.CellCenter(16, 16), stats: Carrier(shadow: 3));
        var hidden = world.SpawnUnit("TANK", 1, FixVec2.CellCenter(17, 16), stats: Tank());
        // The radar building EDBRA (EDRADAR1: reach 3 blocks) of player 2; player 3 has no sight there at all.
        world.SpawnStructure("EDBRA", 2, (20, 20), 0, new UnitStats { MaxHp = 750, Speed = Fix.Zero, SightRadius = 4, Sensor = new SensorStats(3, 0, 0), Structure = new StructureStats() },
            [(20, 20)]);
        Run(world, 1);
        Assert.False(world.IsCellVisible(2, 17, 16)); // beyond the radar's sight of 4 cells
        Assert.True(world.IsVisibleTo(2, hidden)); // the radar mark shows it anyway
        Assert.True(world.IsVisibleTo(3, hidden)); // and to the radar owner's ally
        Assert.False(world.IsVisibleTo(4, hidden));
    }

    [Fact]
    public void A_screamer_jams_enemy_vehicles_in_reach_they_take_no_orders()
    {
        var world = World();
        world.SpawnUnit("EDSCREAMER", 1, FixVec2.CellCenter(16, 16), stats: Carrier(detect: 2, jam: 2));
        var jammed = world.SpawnUnit("TANK", 2, FixVec2.CellCenter(19, 16), stats: Tank());
        var free = world.SpawnUnit("TANK", 2, FixVec2.CellCenter(40, 40), stats: Tank());
        var own = world.SpawnUnit("TANK", 1, FixVec2.CellCenter(17, 17), stats: Tank());
        var site = world.SpawnStructure("BASE", 2, (18, 18), 0, new UnitStats { MaxHp = 500, Speed = Fix.Zero, Structure = new StructureStats() }, [(18, 18)]);
        Run(world, 1);
        Assert.True(jammed.IsJammed);
        Assert.False(free.IsJammed);
        Assert.False(own.IsJammed); // only enemies
        Assert.False(site.IsJammed); // buildings are not jammed
        Assert.True(world.IsVisibleTo(1, jammed)); // the screamer is a radar too

        world.Issue(new MoveCommand(2, [jammed.Id, free.Id], 30, 30));
        world.Issue(new MoveCommand(1, [own.Id], 10, 10));
        Run(world, 1);
        Assert.Equal(UnitOrder.Idle, jammed.Order); // the order was dropped
        Assert.Empty(jammed.CurrentPath);
        Assert.Equal(UnitOrder.Move, free.Order);
        Assert.Equal(UnitOrder.Move, own.Order);
    }

    [Fact]
    public void A_jammed_tanks_own_order_list_waits_until_the_jamming_ends()
    {
        // Any unit, not only a builder (SelfBuildingSiteTests has the builder's case).
        var world = World();
        var tank = world.SpawnUnit("TANK", 2, FixVec2.CellCenter(19, 16), stats: Tank());
        world.Issue(new MoveCommand(2, [tank.Id], 19, 20));
        world.Issue(new MoveCommand(2, [tank.Id], 40, 20, Queue: OrderQueue.Append));
        Run(world, 1);
        var screamer = world.SpawnUnit("EDSCREAMER", 1, FixVec2.CellCenter(16, 18), stats: Carrier(jam: 3));
        for (var i = 0; i < SimWorld.LookRoundInterval && !tank.IsJammed; i++)
            world.Step();
        Assert.True(tank.IsJammed);
        Assert.Equal(UnitOrder.Move, tank.Order); // still on its first move
        for (var i = 0; i < 10 * SimWorld.TicksPerSecond && tank.Order == UnitOrder.Move; i++)
            world.Step();
        Run(world, 2 * SimWorld.LookRoundInterval);
        Assert.True(tank.IsJammed);
        Assert.Equal(UnitOrder.Idle, tank.Order);
        Assert.Equal((19, 20), tank.Position.Cell);
        Assert.Single(tank.Behaviour.QueuedOrders); // it waits for the end of the jamming

        Assert.True(world.ScriptKillUnit(screamer.Id));
        for (var i = 0; i < 40 * SimWorld.TicksPerSecond && tank.Position.Cell != (40, 20); i++)
            world.Step();
        Assert.Equal((40, 20), tank.Position.Cell);
        Assert.Empty(tank.Behaviour.QueuedOrders);
    }

    [Fact]
    public void Stealth_marks_are_deterministic_and_survive_a_snapshot()
    {
        SimWorld Make() => new(new NavGrid(64, 64), seed: 7)
        {
            StatsResolver = b => b switch
            {
                "UCSWSH" => Carrier(shadow: 2),
                "EDSCREAMER" => Carrier(detect: 1, jam: 1),
                "ARMED" => Tank(armed: true),
                _ => Tank(),
            },
        };

        SimWorld Setup()
        {
            var w = Make();
            w.SpawnUnit("UCSWSH", 1, FixVec2.CellCenter(16, 16), stats: Carrier(shadow: 2));
            w.SpawnUnit("TANK", 1, FixVec2.CellCenter(18, 17), stats: Tank());
            w.SpawnUnit("ARMED", 2, FixVec2.CellCenter(24, 16), stats: Tank(armed: true));
            w.SpawnUnit("EDSCREAMER", 2, FixVec2.CellCenter(30, 16), stats: Carrier(detect: 1, jam: 1));
            w.Issue(new MoveCommand(2, [4], 19, 16)); // the screamer drives in
            return w;
        }

        var a = Setup();
        var b = Setup();
        bool hidden = false, jammed = false;
        for (var i = 0; i < 200; i++)
        {
            a.Step();
            b.Step();
            Assert.Equal(a.StateHash(), b.StateHash());
            hidden |= a.Units.Any(u => u.HiddenFrom != 0);
            jammed |= a.Units.Any(u => u.IsJammed);
        }

        Assert.True(hidden && jammed);
        Assert.Contains(a.Units, u => u.HiddenFrom != 0 || u.DetectedBy != 0); // marks to carry
        var json = JsonSerializer.Serialize(a.CaptureSnapshot());
        var restored = Make();
        restored.ApplySnapshot(JsonSerializer.Deserialize<WorldSnapshot>(json)!);
        Assert.Equal(a.StateHash(), restored.StateHash());
        for (var i = 0; i < 100; i++)
        {
            a.Step();
            restored.Step();
            Assert.Equal(a.StateHash(), restored.StateHash());
        }
    }
}
