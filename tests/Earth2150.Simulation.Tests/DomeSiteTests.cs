using System.Text.Json;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;
using Xunit;

namespace Earth2150.Simulation.Tests;

/// <summary>
/// Buildings under a dome (StructureStats.DomeOpeningTicks, UCS; issue #100): the work is done after UnitStats.WorkTicks as without
/// the opening, then the dome opens and the building is ready only when that is over. Each way a site can end in the opening.
/// </summary>
public class DomeSiteTests
{
    private const int Closing = 20;
    private const int Work = 40;
    private const int Opening = 30;
    /// <summary>The work of "LONG": longer than a self-destruction's countdown, so one started in it ends in the opening.</summary>
    private const int LongWork = 300;
    private const int LongOpening = 60;

    private static readonly UnitStats Dome = Building(Work, Opening);

    /// <summary>The same building without an opening: the measure of "the work takes as long as before".</summary>
    private static readonly UnitStats Plain = Building(Work, 0);

    private static readonly UnitStats Long = Building(LongWork, LongOpening);

    private static readonly UnitStats Builder = new() { MaxHp = 300, CanBuild = true, Speed = Fix.FromInt(3), DisableResist = 100 };

    private static UnitStats Building(int work, int opening) => new()
    {
        MaxHp = 1000, Cost = 1000, BuildTicks = work + opening, Speed = Fix.Zero,
        Structure = new StructureStats
        {
            Role = StructureRole.PowerPlant, PowerProduced = 100, Footprint = FootprintShape.Rect(3, 3, 1, 1),
            BuildsAlone = true, DomeClosingTicks = Closing, DomeOpeningTicks = opening,
        },
    };

    /// <summary>A world whose ground rises to the east, so a site has something to level.</summary>
    private static SimWorld World()
    {
        const int cells = 48, vertices = cells + 1;
        var heights = new int[vertices * vertices];
        for (var i = 0; i < heights.Length; i++)
            heights[i] = i % vertices * 77;
        var world = new SimWorld(new NavGrid(cells, cells), seed: 5)
        {
            StatsResolver = blueprint => blueprint switch { "DOME" => Dome, "PLAIN" => Plain, "LONG" => Long, _ => Builder },
            Heights = new TerrainHeights(vertices, vertices, heights),
        };
        world.SetMoney(1, 5000);
        return world;
    }

    /// <summary>Orders a building without builders and steps until its site is up: it has done one tick then.</summary>
    private static Unit PutUp(SimWorld world, string blueprint)
    {
        world.Issue(new BuildCommand(1, [], blueprint, 21, 21, 0));
        world.Step();
        var site = Assert.Single(world.Units, u => u.IsStructure);
        Assert.True(site.UnderConstruction);
        Assert.Equal(Fix.One, site.BuildProgress);
        return site;
    }

    private static void RunTo(SimWorld world, Unit site, int progress)
    {
        for (var i = site.BuildProgress.FloorToInt(); i < progress; i++)
            world.Step();
        Assert.Equal(Fix.FromInt(progress), site.BuildProgress);
        Assert.True(site.UnderConstruction);
    }

    /// <summary>The heights of the site's 4×4 vertices.</summary>
    private static int[] Ground(SimWorld world) =>
        Enumerable.Range(20, 4).SelectMany(y => Enumerable.Range(20, 4).Select(x => world.Heights![x, y])).ToArray(); // non-null: World sets them

    [Fact]
    public void The_builder_that_put_the_site_up_is_held_while_the_dome_closes_and_not_for_its_opening()
    {
        var world = World();
        var builder = world.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(17, 21), stats: Builder);
        world.Issue(new BuildCommand(1, [builder.Id], "DOME", 21, 21, 0));
        Unit? found = null;
        for (var i = 0; i < 40 * SimWorld.TicksPerSecond && found == null; i++)
        {
            world.Step();
            found = world.Units.FirstOrDefault(u => u.IsStructure);
        }

        var site = Assert.IsType<Unit>(found);
        Assert.Equal(Fix.One, site.BuildProgress); // the first unit of work falls in the tick it goes up
        for (var i = 1; i < Closing; i++)
        {
            Assert.True(builder.Order == UnitOrder.Build, $"{builder.Order} at progress {site.BuildProgress}");
            Assert.Equal(site.Id, builder.BuildSiteId);
            world.Step();
        }

        Assert.Equal(Fix.FromInt(Closing), site.BuildProgress);
        Assert.Equal(UnitOrder.Build, builder.Order); // the tick before the release
        world.Step(); // units go before the site they are on: it reads the full closing on its next tick
        Assert.Equal(UnitOrder.Idle, builder.Order);
        Assert.Equal(Fix.FromInt(Closing + 1), site.BuildProgress);
        Assert.True(site.UnderConstruction);
        Assert.True(Closing + 1 < Work); // far before the work is over, let alone the opening: a hold for Closing + Opening would reach past it
    }

    [Fact]
    public void A_building_is_ready_only_when_its_dome_has_opened()
    {
        var world = World();
        var site = PutUp(world, "DOME");
        var completed = 0;
        for (var tick = 2; tick <= Work + Opening; tick++) // the step that put it up was its first tick
        {
            Assert.True(site.UnderConstruction, $"ready before tick {tick}");
            Assert.Equal(0, world.PowerOutput(site));
            Assert.Equal(0, completed);
            world.Step();
            completed += world.Events.OfType<ConstructionCompleted>().Count(e => e.StructureId == site.Id);
        }

        Assert.False(site.UnderConstruction);
        Assert.Equal(1, completed);
        Assert.Equal(100, world.PowerOutput(site));
        for (var i = 0; i < Opening; i++)
        {
            world.Step();
            Assert.DoesNotContain(world.Events, e => e is ConstructionCompleted);
        }
    }

    [Fact]
    public void The_work_goes_as_for_the_same_building_without_an_opening()
    {
        World_and_site("DOME", out var world, out var site);
        World_and_site("PLAIN", out var other, out var plain);
        for (var tick = 1; tick < Work; tick++)
        {
            Assert.Equal(plain.Hp, site.Hp);
            Assert.Equal(Ground(other), Ground(world));
            Assert.Equal(SimWorld.UnusedCredits(plain), SimWorld.UnusedCredits(site));
            Assert.InRange(site.Hp, 1, site.MaxHp - 1);
            Assert.True(Ground(world).Distinct().Count() > 1, $"level before the work is done, at {tick}");
            world.Step();
            other.Step();
        }

        // The work is done: the plain building is ready, the other whole, level and paid for, its dome still closed.
        Assert.False(plain.UnderConstruction);
        Assert.True(site.UnderConstruction);
        Assert.Equal(Fix.FromInt(Work), site.BuildProgress);
        Assert.Equal(site.MaxHp, site.Hp);
        Assert.Equal(plain.Hp, site.Hp);
        Assert.Single(Ground(world).Distinct());
        Assert.Equal(Ground(other), Ground(world));
        Assert.Equal(0, SimWorld.UnusedCredits(site));

        static void World_and_site(string blueprint, out SimWorld world, out Unit site)
        {
            world = World();
            site = PutUp(world, blueprint);
        }
    }

    [Fact]
    public void Damage_taken_while_the_dome_opens_stays()
    {
        var world = World();
        var site = PutUp(world, "DOME");
        RunTo(world, site, Work + 5);
        Assert.True(world.ScriptSetHp(site.Id, 400));
        for (var i = Work + 5; i < Work + Opening; i++)
            world.Step();
        Assert.False(site.UnderConstruction);
        Assert.Equal(400, site.Hp);
    }

    [Fact]
    public void A_building_destroyed_while_its_dome_opens_is_never_completed()
    {
        var world = World();
        var site = PutUp(world, "DOME");
        RunTo(world, site, Work + Opening - 1); // the next tick would complete it
        Assert.True(world.ScriptKillUnit(site.Id));
        var destroyed = 0;
        for (var i = 0; i < Opening; i++)
        {
            world.Step();
            destroyed += world.Events.OfType<UnitDestroyed>().Count(e => e.UnitId == site.Id);
            Assert.DoesNotContain(world.Events, e => e is ConstructionCompleted);
        }

        Assert.Equal(1, destroyed);
        Assert.Null(world.Find(site.Id));
    }

    [Fact]
    public void A_self_destruction_that_ends_while_the_dome_opens_gives_nothing_back()
    {
        var world = World();
        var site = PutUp(world, "LONG");
        RunTo(world, site, LongWork + 20 - SimWorld.SelfDestructTicks);
        Assert.True(SimWorld.UnusedCredits(site) > 0); // started in the work
        world.Issue(new SelfDestructCommand(1, site.Id, true));
        var money = world.Player(1).Money;
        ConstructionCancelled? cancelled = null;
        for (var i = 0; i < SimWorld.SelfDestructTicks + 5 && cancelled == null; i++)
        {
            world.Step();
            cancelled = world.Events.OfType<ConstructionCancelled>().SingleOrDefault();
        }

        Assert.NotNull(cancelled);
        Assert.InRange(site.BuildProgress.FloorToInt(), LongWork + 1, LongWork + LongOpening - 1); // it ended in the opening
        Assert.Equal(0, cancelled.Refund);
        Assert.Equal(money, world.Player(1).Money);
    }

    [Fact]
    public void A_site_handed_over_while_its_dome_opens_goes_on_from_there()
    {
        var world = World();
        world.SetMoney(2, 0);
        var site = PutUp(world, "DOME");
        RunTo(world, site, Work + 10);
        var copy = world.ScriptTransferUnit(site.Id, 2);
        Assert.NotNull(copy);
        Assert.NotEqual(site.Id, copy.Id);
        Assert.Equal(2, copy.Owner);
        for (var i = Work + 10; i < Work + Opening; i++)
        {
            Assert.True(copy.UnderConstruction, $"ready after {i} ticks");
            world.Step();
        }

        Assert.False(copy.UnderConstruction);
        Assert.Equal(copy.MaxHp, copy.Hp);
    }

    [Fact]
    public void A_snapshot_in_the_middle_of_the_opening_goes_on_in_step_with_the_live_world()
    {
        var a = World();
        RunTo(a, PutUp(a, "DOME"), Work + 10);
        var b = World();
        b.ApplySnapshot(JsonSerializer.Deserialize<WorldSnapshot>(JsonSerializer.Serialize(a.CaptureSnapshot()))!); // non-null: a snapshot just written
        var copy = Assert.Single(b.Units, u => u.IsStructure);
        for (var i = Work + 10; i < Work + Opening; i++)
        {
            Assert.True(copy.UnderConstruction, $"ready after {i} ticks");
            Assert.Equal(a.StateHash(), b.StateHash());
            a.Step();
            b.Step();
        }

        Assert.False(copy.UnderConstruction);
        Assert.Equal(a.StateHash(), b.StateHash());
    }
}
