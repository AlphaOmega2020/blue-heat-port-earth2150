using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;
using Xunit;

namespace Earth2150.Simulation.Tests;

/// <summary>Buildings stand on the cells their shape, anchor and heading give: the simulation computes them (issue #36).</summary>
public class FootprintShapeTests
{
    // Simulation headings (binary angle, 0 = east, 0x4000 = south) of the four quarter turns.
    private const int East = 0, South = 0x4000, West = 0x8000, North = 0xC000;

    private static UnitStats Building(FootprintShape? shape) => new()
    {
        MaxHp = 1000, Cost = 100, BuildTicks = 20, Speed = Fix.Zero, Structure = new StructureStats { Footprint = shape },
    };

    private static SimWorld World(UnitStats site) =>
        new(new NavGrid(48, 48), seed: 3) { StatsResolver = blueprint => blueprint == "SITE" ? site : new UnitStats { MaxHp = 100 } };

    [Fact]
    public void A_shape_turns_with_the_building_about_its_own_cell()
    {
        // Two cells facing east: the anchor and the one east of it.
        var stats = Building(FootprintShape.Rect(2, 1));
        Assert.Equal([(10, 10), (11, 10)], SimWorld.FootprintOf(stats, (10, 10), East));
        Assert.Equal([(10, 10), (10, 11)], SimWorld.FootprintOf(stats, (10, 10), South));
        Assert.Equal([(10, 10), (9, 10)], SimWorld.FootprintOf(stats, (10, 10), West));
        Assert.Equal([(10, 10), (10, 9)], SimWorld.FootprintOf(stats, (10, 10), North));
    }

    [Fact]
    public void A_building_without_a_shape_takes_its_anchor_cell()
    {
        Assert.Equal([(7, 9)], SimWorld.FootprintOf(Building(null), (7, 9), South));
    }

    [Fact]
    public void Headings_are_rounded_to_the_nearest_quarter_turn()
    {
        var stats = Building(FootprintShape.Rect(2, 1));
        Assert.Equal(SimWorld.FootprintOf(stats, (5, 5), East), SimWorld.FootprintOf(stats, (5, 5), 0x1F00));
        Assert.Equal(SimWorld.FootprintOf(stats, (5, 5), South), SimWorld.FootprintOf(stats, (5, 5), 0x2100));
        Assert.Equal(SimWorld.FootprintOf(stats, (5, 5), North), SimWorld.FootprintOf(stats, (5, 5), 0xD000));
        Assert.Equal(East, FootprintShape.Quarter(0xFFFF));
        Assert.Equal(South, FootprintShape.Quarter(0x2000));
    }

    [Fact]
    public void A_build_command_takes_the_cells_from_the_shape_not_from_the_sender()
    {
        var world = World(Building(FootprintShape.Rect(3, 2, 1, 1)));
        world.SetMoney(1, 1000);
        world.Issue(new BuildCommand(1, [], "SITE", 20, 20, South + 0x300));
        world.Step();

        var site = world.Units.Single(u => u.TypeId == "SITE");
        Assert.Equal(South, site.Heading); // rounded to the quarter turn
        // 3 wide and 2 deep facing east, turned south about the anchor (1, 1) of the block: 2 wide and 3 deep.
        Assert.Equal(SimWorld.FootprintOf(site.Stats, (20, 20), South).OrderBy(c => c).ToList(), site.Footprint.OrderBy(c => c).ToList());
        Assert.Equal(6, site.Footprint.Count);
        Assert.All(site.Footprint, c => Assert.True(world.Nav.IsOccupied(c.X, c.Y)));
    }

    [Fact]
    public void A_site_over_blocked_ground_is_refused_by_its_computed_cells()
    {
        var world = World(Building(FootprintShape.Rect(2, 2)));
        world.Nav.SetTerrainCost(21, 21, NavGrid.Blocked); // the far corner of the 2 × 2 block
        world.SetMoney(1, 1000);
        var log = new List<SimEvent>();
        world.Issue(new BuildCommand(1, [], "SITE", 20, 20, East));
        world.Step();
        log.AddRange(world.Events);

        Assert.DoesNotContain(world.Units, u => u.TypeId == "SITE");
        Assert.Contains(log, e => e is CommandRejected { Reason: "site blocked" });
    }

    [Fact]
    public void Spawning_a_structure_without_cells_computes_them()
    {
        var stats = Building(FootprintShape.Rect(2, 2));
        var world = World(stats);
        var spawned = world.SpawnStructure("SITE", 1, (10, 10), East, stats);
        Assert.Equal(SimWorld.FootprintOf(stats, (10, 10), East), spawned.Footprint);
        Assert.All(spawned.Footprint, c => Assert.True(world.Nav.IsOccupied(c.X, c.Y)));
    }
}
