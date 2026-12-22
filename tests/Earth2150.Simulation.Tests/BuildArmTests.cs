using System.Text.Json;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;
using Xunit;

namespace Earth2150.Simulation.Tests;

/// <summary>
/// A builder's crane (SimWorld.BuildArm), as in the original: it goes up before the scaffold is put up, stays up while the
/// builder is at work, and the builder neither drives off nor starts anything else before it is down again.
/// </summary>
public class BuildArmTests
{
    private const int Raise = 13;
    private const int Lower = 9;
    private const int Closing = 20;

    private static readonly UnitStats Alone = Building(alone: true);
    private static readonly UnitStats Manual = Building(alone: false);
    private static readonly UnitStats Wall = new() { MaxHp = 100, Cost = 10, BuildTicks = 10, Speed = Fix.Zero, Works = WorksKind.Wall };
    private static readonly UnitStats Tank = new() { MaxHp = 200, Speed = Fix.FromInt(3) };

    private static UnitStats Building(bool alone) => new()
    {
        MaxHp = 1000, Cost = 100, BuildTicks = 60, Speed = Fix.Zero,
        Structure = new StructureStats { Footprint = FootprintShape.Rect(3, 3, 1, 1), BuildsAlone = alone, DomeClosingTicks = alone ? Closing : 0 },
    };

    private static UnitStats Builder(bool arm = true) => new()
    {
        MaxHp = 300, CanBuild = true, Speed = Fix.FromInt(3), DisableResist = 100, Builder = new BuilderStats { Wall = "WALL" },
        BuildArmRaiseTicks = arm ? Raise : 0, BuildArmLowerTicks = arm ? Lower : 0,
    };

    private static SimWorld World(int money = 1000)
    {
        var world = new SimWorld(new NavGrid(64, 64), seed: 5)
        {
            StatsResolver = blueprint => blueprint switch { "ALONE" => Alone, "MANUAL" => Manual, "WALL" => Wall, "TANK" => Tank, _ => Builder() },
        };
        world.SetMoney(1, money);
        return world;
    }

    private static Unit Spawn(SimWorld world, bool arm = true) => world.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(17, 21), stats: Builder(arm));

    private static Unit? Site(SimWorld world) => world.Units.FirstOrDefault(u => u.IsStructure);

    private static void Run(SimWorld world, Func<bool> until, int ticks = 1000)
    {
        for (var i = 0; i < ticks && !until(); i++)
            world.Step();
        Assert.True(until(), "not reached");
    }

    private static int TickOfSite(bool arm)
    {
        var world = World();
        var builder = Spawn(world, arm);
        world.Issue(new BuildCommand(1, [builder.Id], "ALONE", 21, 21, 0));
        Run(world, () => Site(world) != null);
        return world.Tick;
    }

    [Fact]
    public void The_scaffold_goes_up_once_the_crane_is_up()
    {
        // The countdown of the raise, and the tick that starts it (0x43AFB0: state 64 sets it, 66 counts it down and then builds).
        Assert.Equal(TickOfSite(arm: false) + Raise + 1, TickOfSite(arm: true));

        var world = World();
        var builder = Spawn(world);
        world.Issue(new BuildCommand(1, [builder.Id], "ALONE", 21, 21, 0));
        Run(world, () => builder.BuildArm == BuildArmPhase.Raising);
        Assert.Equal(Raise, builder.BuildArmTicks);
        Assert.Equal(1000, world.Player(1).Money);
        Run(world, () => Site(world) != null);
        Assert.Equal(BuildArmPhase.Up, builder.BuildArm);
    }

    [Theory]
    [InlineData("ALONE")]
    [InlineData("MANUAL")]
    public void The_builder_lowers_its_crane_after_the_work_and_only_then_goes_on_with_its_list(string blueprint)
    {
        var world = World();
        var builder = Spawn(world);
        world.Issue(new BuildCommand(1, [builder.Id], blueprint, 21, 21, 0));
        world.Issue(new MoveCommand(1, [builder.Id], 17, 40, Queue: OrderQueue.Append));
        Run(world, () => Site(world) != null);
        var site = Site(world)!; // non-null: the run above ended on it
        while (builder.BuildArm == BuildArmPhase.Up)
            world.Step();
        Assert.Equal(BuildArmPhase.Lowering, builder.BuildArm);
        Assert.Equal(Lower, builder.BuildArmTicks);
        if (blueprint == "ALONE")
            Assert.InRange(site.BuildProgress.FloorToInt(), Closing, Closing + 1);
        else
            Assert.False(site.UnderConstruction);

        var position = builder.Position;
        for (var i = 0; i < Lower; i++)
        {
            world.Step();
            Assert.Equal(BuildArmPhase.Lowering, builder.BuildArm);
            Assert.Equal(position, builder.Position);
            Assert.Single(builder.Behaviour.QueuedOrders);
        }

        world.Step();
        Assert.Equal(BuildArmPhase.Down, builder.BuildArm);
        Run(world, () => builder.Position.Cell == (17, 40));
    }

    [Theory]
    [InlineData(BuildArmPhase.Raising, true)]
    [InlineData(BuildArmPhase.Raising, false)]
    [InlineData(BuildArmPhase.Up, true)]
    [InlineData(BuildArmPhase.Up, false)]
    [InlineData(BuildArmPhase.Lowering, false)]
    public void An_order_waits_until_the_crane_is_down(BuildArmPhase phase, bool stop)
    {
        var world = World();
        var builder = Spawn(world);
        world.Issue(new BuildCommand(1, [builder.Id], "ALONE", 21, 21, 0));
        Run(world, () => builder.BuildArm == phase);
        world.Step(); // in the middle of it
        var (position, heading) = (builder.Position, builder.Heading);
        world.Issue(stop ? new StopCommand(1, [builder.Id]) : new MoveCommand(1, [builder.Id], 17, 40));
        var waited = 0;
        for (; waited < 100 && (waited == 0 || builder.BuildArm != BuildArmPhase.Down); waited++)
        {
            world.Step();
            Assert.Equal((position, heading), (builder.Position, builder.Heading));
        }

        // The whole way down, also from half way up; one already on its way down just finishes.
        Assert.Equal(phase == BuildArmPhase.Lowering ? Lower : Lower + 2, waited);
        Assert.Equal(phase == BuildArmPhase.Raising, Site(world) == null);
        Assert.Equal(phase == BuildArmPhase.Raising ? 1000 : 900, world.Player(1).Money);
        if (stop)
            Assert.Equal(UnitOrder.Idle, builder.Order);
        else
            Run(world, () => builder.Position.Cell == (17, 40));
    }

    [Fact]
    public void A_place_taken_while_the_crane_goes_up_is_refused_and_the_crane_goes_down()
    {
        var world = World();
        var builder = Spawn(world);
        world.Issue(new BuildCommand(1, [builder.Id], "ALONE", 21, 21, 0));
        Run(world, () => builder.BuildArm == BuildArmPhase.Raising);
        world.SpawnUnit("TANK", 2, FixVec2.CellCenter(21, 21), stats: Tank);
        Run(world, () => builder.Order == UnitOrder.Idle, Raise + 2);
        Assert.Equal(BuildArmPhase.Lowering, builder.BuildArm);
        Assert.Null(Site(world));
        Assert.Equal(1000, world.Player(1).Money);
        Run(world, () => builder.BuildArm == BuildArmPhase.Down, Lower + 1);
    }

    [Fact]
    public void Short_of_money_the_builder_waits_with_its_crane_up()
    {
        var world = World(money: 40);
        var builder = Spawn(world);
        world.Issue(new BuildCommand(1, [builder.Id], "ALONE", 21, 21, 0));
        Run(world, () => builder.BuildArm == BuildArmPhase.Up);
        for (var i = 0; i < 5 * SimWorld.ScriptCycleTicks; i++)
        {
            world.Step();
            Assert.Equal(BuildArmPhase.Up, builder.BuildArm);
        }

        Assert.Null(Site(world));
        world.SetMoney(1, 140);
        Run(world, () => Site(world) != null, SimWorld.ScriptCycleTicks);
    }

    [Fact]
    public void The_crane_goes_down_and_up_again_between_the_pieces_of_a_wall()
    {
        var world = World();
        var builder = Spawn(world);
        world.Issue(new BuildWallCommand(1, [builder.Id], (21, 20), (21, 23)));
        var raised = 0;
        var before = BuildArmPhase.Down;
        for (var i = 0; i < 4000 && (i < 5 || builder.Order != UnitOrder.Idle || builder.BuildArm != BuildArmPhase.Down); i++)
        {
            var position = builder.Position;
            world.Step();
            if (before != BuildArmPhase.Down && builder.BuildArm != BuildArmPhase.Down)
                Assert.Equal(position, builder.Position);
            raised += before == BuildArmPhase.Raising && builder.BuildArm == BuildArmPhase.Up ? 1 : 0;
            if (before == BuildArmPhase.Up)
                Assert.True(builder.BuildArm is BuildArmPhase.Up or BuildArmPhase.Lowering);
            before = builder.BuildArm;
        }

        var pieces = world.Units.Where(u => u.Stats.Works == WorksKind.Wall).ToList();
        Assert.Equal(4, pieces.Count);
        Assert.All(pieces, p => Assert.False(p.UnderConstruction));
        Assert.Equal(4, raised);
    }

    [Fact]
    public void Knocked_out_the_builder_keeps_its_crane_as_it_is()
    {
        var world = World();
        var builder = Spawn(world);
        world.Issue(new BuildCommand(1, [builder.Id], "ALONE", 21, 21, 0));
        Run(world, () => builder.BuildArm == BuildArmPhase.Lowering);
        world.Step();
        var left = builder.BuildArmTicks;
        typeof(Unit).GetProperty(nameof(Unit.Electronics))!.SetValue(builder, Unit.ElectronicsCap); // non-null: named by nameof; does not recover
        for (var i = 0; i < 3 * Lower; i++)
            world.Step();
        Assert.Equal((BuildArmPhase.Lowering, left), (builder.BuildArm, builder.BuildArmTicks));
    }

    [Theory]
    [InlineData(BuildArmPhase.Raising)]
    [InlineData(BuildArmPhase.Up)]
    [InlineData(BuildArmPhase.Lowering)]
    public void A_snapshot_carries_the_crane_and_goes_on_in_step(BuildArmPhase phase)
    {
        var a = World();
        var builder = Spawn(a);
        a.Issue(new BuildCommand(1, [builder.Id], "ALONE", 21, 21, 0));
        a.Issue(new MoveCommand(1, [builder.Id], 17, 40, Queue: OrderQueue.Append));
        Run(a, () => builder.BuildArm == phase);
        a.Step();
        a.Step();
        Assert.Equal(phase, builder.BuildArm);
        var b = World();
        b.ApplySnapshot(JsonSerializer.Deserialize<WorldSnapshot>(JsonSerializer.Serialize(a.CaptureSnapshot()))!); // non-null: a snapshot just written
        var copy = b.Units.Single(u => u.TypeId == "BUILDER");
        Assert.Equal((phase, builder.BuildArmTicks), (copy.BuildArm, copy.BuildArmTicks));
        for (var i = 0; i < 200; i++)
        {
            Assert.Equal(a.StateHash(), b.StateHash());
            a.Step();
            b.Step();
        }

        Assert.Equal(a.StateHash(), b.StateHash());
    }

    [Fact]
    public void A_wait_out_of_range_in_a_snapshot_does_not_lock_the_builder()
    {
        var a = World();
        var builder = Spawn(a);
        a.Issue(new BuildCommand(1, [builder.Id], "ALONE", 21, 21, 0));
        Run(a, () => builder.BuildArm == BuildArmPhase.Lowering);
        var snapshot = a.CaptureSnapshot();
        snapshot.Entities.Single(e => e.Id == builder.Id).Activity!.BuildArmTicks = int.MaxValue; // non-null: captured with the entity
        var b = World();
        b.ApplySnapshot(snapshot);
        Assert.Equal(Lower, b.Units.Single(u => u.TypeId == "BUILDER").BuildArmTicks);
    }
}
