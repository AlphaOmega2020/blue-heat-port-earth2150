using Earth2150.AI;
using Earth2150.Simulation;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;
using Xunit;

namespace Earth2150.Mission.Tests;

/// <summary>
/// The computer player's rules for its construction sites (game/src/AI/AiConstruction.cs, linked). The construction site its idle
/// builder goes to: never a finished building, nor one that builds itself (UCS; SimWorld.TakesHelp), even a
/// stalled one; a stalled site first, lowest id; otherwise the one with the most work left, then the lowest id. The sites are real
/// ones, put up by builders in a world (as in Simulation.Tests' SelfBuildingSiteTests). How many sites it has at once: no limit for
/// a side with builders, a limit by difficulty for the self-assembling one.
/// </summary>
public class AiConstructionTests
{
    private const int Total = 120;

    private static readonly UnitStats Builder = new() { MaxHp = 300, CanBuild = true, Speed = Fix.FromInt(3), DisableResist = 100 };

    private static UnitStats Building(bool alone) => new()
    {
        MaxHp = 1000, Cost = 100, BuildTicks = Total, Speed = Fix.Zero,
        Structure = new StructureStats { Footprint = FootprintShape.Rect(3, 3, 1, 1), BuildsAlone = alone, DomeClosingTicks = alone ? 20 : 0 },
    };

    private static readonly UnitStats Depot = Building(alone: true);
    private static readonly UnitStats Manual = Building(alone: false);

    private static SimWorld World()
    {
        var world = new SimWorld(new NavGrid(64, 64), seed: 5)
        {
            StatsResolver = blueprint => blueprint switch { "DEPOT" => Depot, "MANUAL" => Manual, _ => Builder },
        };
        world.SetMoney(1, 1000);
        return world;
    }

    /// <summary>Puts a site up at (21, <paramref name="y"/>) with a builder of its own; returns the site and the builder.</summary>
    private static (Unit Site, Unit Builder) Put(SimWorld world, string blueprint, int y)
    {
        var builder = world.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(17, y), stats: Builder);
        world.Issue(new BuildCommand(1, [builder.Id], blueprint, 21, y, 0));
        for (var i = 0; i < 40 * SimWorld.TicksPerSecond; i++)
        {
            if (world.Units.FirstOrDefault(u => u.IsStructure && u.Position.Cell == (21, y)) is { } site)
                return (site, builder);
            world.Step();
        }

        throw new Xunit.Sdk.XunitException($"No site went up at (21,{y}).");
    }

    /// <summary>The builder leaves its site: it stands still from here on.</summary>
    private static void Abandon(SimWorld world, Unit builder)
    {
        world.Issue(new StopCommand(1, [builder.Id]));
        world.Step();
    }

    private static void Run(SimWorld world, int ticks)
    {
        for (var i = 0; i < ticks; i++)
            world.Step();
    }

    /// <summary>The choice, with every site shown to be under construction at that moment.</summary>
    private static Unit? Choose(IReadOnlyList<Unit> sites, params int[] stalled)
    {
        Assert.All(sites, s => Assert.True(s.UnderConstruction, $"site {s.Id} is done ({s.BuildProgress})"));
        return AiConstruction.SiteToHelp(sites, new HashSet<int>(stalled));
    }

    /// <summary>A building as a level places it: finished, its <see cref="Unit.BuildProgress"/> still 0.</summary>
    private static Unit Finished(SimWorld world, int x, int y)
    {
        var building = world.SpawnStructure("MANUAL", 1, (x, y), 0, Manual);
        Assert.False(building.UnderConstruction);
        Assert.False(building.InDelivery);
        Assert.Equal(Fix.Zero, building.BuildProgress);
        return building;
    }

    [Theory]
    [InlineData(AiDifficulty.Easy)]
    [InlineData(AiDifficulty.Normal)]
    [InlineData(AiDifficulty.Hard)]
    [InlineData(AiDifficulty.Expert)]
    public void A_side_with_builders_has_no_limit_on_sites_at_once(AiDifficulty difficulty) =>
        Assert.Equal(int.MaxValue, AiConstruction.SitesAtOnce(selfAssembling: false, difficulty));

    [Theory]
    [InlineData(AiDifficulty.Easy, 1)]
    [InlineData(AiDifficulty.Normal, 2)]
    [InlineData(AiDifficulty.Hard, 3)]
    [InlineData(AiDifficulty.Expert, 3)]
    public void The_self_assembling_side_has_a_limit_by_difficulty(AiDifficulty difficulty, int limit) =>
        Assert.Equal(limit, AiConstruction.SitesAtOnce(selfAssembling: true, difficulty));

    [Fact]
    public void A_finished_building_is_never_chosen_even_with_the_lowest_id_or_when_stalled()
    {
        var world = World();
        var done = Finished(world, 40, 21); // finished first: the lowest id, and the whole build time as work left
        var (site, _) = Put(world, "MANUAL", 31);
        Run(world, 30);
        Assert.True(done.Id < site.Id);
        Assert.True(site.UnderConstruction);
        Assert.False(done.UnderConstruction);
        Assert.True(site.BuildProgress > done.BuildProgress); // by work left alone the finished one would be the one

        Assert.Same(site, AiConstruction.SiteToHelp([done, site], new HashSet<int>()));
        Assert.Same(site, AiConstruction.SiteToHelp([site, done], new HashSet<int> { done.Id }));
        Assert.Null(AiConstruction.SiteToHelp([done], new HashSet<int>()));
        Assert.Null(AiConstruction.SiteToHelp([done], new HashSet<int> { done.Id }));
    }

    [Fact]
    public void A_site_that_builds_itself_is_never_chosen_even_when_stalled()
    {
        var world = World();
        var (depot, _) = Put(world, "DEPOT", 21);
        Run(world, 10);
        Assert.False(SimWorld.TakesHelp(depot)); // the trigger: it is under construction and still takes no help
        Assert.Null(Choose([depot]));
        Assert.Null(Choose([depot], depot.Id));
    }

    [Fact]
    public void A_stalled_site_that_builds_itself_gives_way_to_one_that_needs_its_builder()
    {
        var world = World();
        var (depot, _) = Put(world, "DEPOT", 21);
        var (manual, _) = Put(world, "MANUAL", 31);
        Run(world, 10);
        Assert.True(depot.Id < manual.Id);
        Assert.False(SimWorld.TakesHelp(depot));
        Assert.True(SimWorld.TakesHelp(manual));
        Assert.Same(manual, Choose([depot, manual], depot.Id));
    }

    [Fact]
    public void A_site_that_builds_itself_with_the_most_work_left_gives_way_to_one_that_needs_its_builder()
    {
        var world = World();
        var (manual, _) = Put(world, "MANUAL", 21);
        Run(world, 30);
        var (depot, _) = Put(world, "DEPOT", 31);
        Run(world, 10);
        Assert.True(depot.BuildProgress < manual.BuildProgress); // by work left alone the depot would be the one
        Assert.False(SimWorld.TakesHelp(depot));
        Assert.True(SimWorld.TakesHelp(manual));
        Assert.Same(manual, Choose([manual, depot]));
    }

    [Fact]
    public void A_stalled_site_goes_before_the_one_with_the_most_work_left_and_the_lowest_id_among_the_stalled_first()
    {
        var world = World();
        var (first, firstBuilder) = Put(world, "MANUAL", 21);
        Run(world, 30);
        var (second, secondBuilder) = Put(world, "MANUAL", 31);
        Abandon(world, secondBuilder);
        Abandon(world, firstBuilder);
        Run(world, 5);
        Assert.True(first.Id < second.Id);
        Assert.True(second.BuildProgress < first.BuildProgress); // the second has the most work left

        Assert.Same(second, Choose([first, second])); // nothing stalled: the most work left
        Assert.Same(first, Choose([first, second], first.Id)); // stalled before the most work left
        Assert.Same(first, Choose([second, first], second.Id, first.Id)); // both stalled: the lowest id, whatever the order of the list
    }

    [Fact]
    public void Sites_with_the_same_work_left_go_by_the_lowest_id()
    {
        var world = World();
        var (first, firstBuilder) = Put(world, "MANUAL", 21);
        Abandon(world, firstBuilder);
        var (second, secondBuilder) = Put(world, "MANUAL", 31);
        Abandon(world, secondBuilder);
        Run(world, 5);
        Assert.True(first.Id < second.Id);
        Assert.Equal(first.BuildProgress, second.BuildProgress);
        Assert.Same(first, Choose([second, first])); // the list in the other order than the ids
    }
}
