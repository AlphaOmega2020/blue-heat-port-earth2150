using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Scripting;
using Earth2150.Simulation.Units;
using Xunit;

namespace Earth2150.Simulation.Tests;

public class VisibilityTests
{
    private static SimWorld World() => new(new NavGrid(40, 40), seed: 11);

    private static UnitStats Scout(int sight, Fix? speed = null, params WeaponStats[] weapons) =>
        new() { MaxHp = 200, SightRadius = sight, Speed = speed ?? Fix.FromInt(2), Weapons = weapons };

    private static WeaponStats Gun(int range) => new() { Id = "GUN", Range = Fix.FromInt(range), Damage = 50, ShootDelay = 10 };

    private static void Run(SimWorld world, int ticks, List<SimEvent>? log = null)
    {
        for (var i = 0; i < ticks; i++)
        {
            world.Step();
            log?.AddRange(world.Events);
        }
    }

    [Fact]
    public void Units_reveal_their_sight_radius_and_explored_cells_are_remembered()
    {
        var world = World();
        var scout = world.SpawnUnit("SCOUT", 1, FixVec2.CellCenter(10, 10), stats: Scout(sight: 5));
        world.Step();

        Assert.True(world.IsCellVisible(1, 10, 10));
        Assert.True(world.IsCellVisible(1, 15, 10)); // on the radius
        Assert.True(world.IsCellVisible(1, 13, 14)); // 3² + 4² = 25 <= r² + r
        Assert.False(world.IsCellVisible(1, 16, 10));
        Assert.False(world.IsCellVisible(1, 14, 14)); // corner beyond the disc
        Assert.False(world.IsCellVisible(2, 10, 10)); // another player sees nothing

        world.Issue(new MoveCommand(1, [scout.Id], 30, 10));
        Run(world, 20 * SimWorld.TicksPerSecond);

        Assert.Equal((30, 10), scout.Position.Cell);
        Assert.False(world.IsCellVisible(1, 10, 10));
        Assert.True(world.IsExplored(1, 10, 10));
        Assert.True(world.IsCellVisible(1, 30, 10));
        Assert.False(world.IsExplored(1, 10, 30));
    }

    [Fact]
    public void A_point_off_the_map_or_on_a_missing_layer_is_not_explored_though_its_block_is()
    {
        // 33 cells wide: column 33 is off the map but shares the block 32..35 with column 32.
        var world = new SimWorld(new NavGrid(33, 33), seed: 11);
        world.SpawnUnit("SCOUT", 1, FixVec2.CellCenter(32, 32), stats: Scout(sight: 1));
        world.Step();

        Assert.True(world.IsPointExplored(1, 32, 32));
        Assert.False(world.IsPointExplored(1, 33, 32));
        Assert.False(world.IsPointExplored(1, -1, 0));
        Assert.False(world.IsPointExplored(1, 32, 32, SimWorld.UndergroundLayer)); // no underground in this world
    }

    [Fact]
    public void Allies_share_vision_and_the_neutral_owner_has_none()
    {
        var world = World();
        var enemy = world.SpawnUnit("ENEMY", 3, FixVec2.CellCenter(30, 30), stats: Scout(sight: 4));
        world.SpawnUnit("ALLY", 2, FixVec2.CellCenter(28, 30), stats: Scout(sight: 4));
        var critter = world.SpawnUnit("NEUTRAL", SimWorld.NeutralOwner, FixVec2.CellCenter(5, 5), stats: Scout(sight: 8));
        world.SpawnUnit("OWN", 1, FixVec2.CellCenter(5, 30), stats: Scout(sight: 4));
        world.Step();

        Assert.False(world.IsVisibleTo(1, enemy));
        Assert.False(world.IsVisibleTo(1, critter));
        Assert.False(world.IsCellVisible(SimWorld.NeutralOwner, 5, 5));

        // Player 2 regards player 1 as an ally: player 1 gets player 2's vision (one direction is enough).
        world.Scripting.SetRelation(2, 1, Relation.Ally);
        Run(world, SimWorld.VisionInterval);

        Assert.True(world.IsVisibleTo(1, enemy));
        Assert.True(world.IsCellVisible(1, 28, 30));
        Assert.False(world.IsCellVisible(2, 5, 30)); // player 1 did not share back
        Assert.True(world.SharesVision(2, 1));
        Assert.False(world.SharesVision(1, 2));
    }

    [Fact]
    public void Buildings_are_visible_when_any_footprint_cell_is_in_sight()
    {
        var world = World();
        var footprint = new List<(int X, int Y)>();
        for (var y = 20; y < 24; y++)
        {
            for (var x = 20; x < 24; x++)
                footprint.Add((x, y));
        }

        var depot = world.SpawnStructure("DEPOT", 2, (20, 20), 0, new UnitStats { MaxHp = 500, Speed = Fix.Zero, Structure = new StructureStats() }, footprint);
        world.SpawnUnit("SCOUT", 1, FixVec2.CellCenter(23, 29), stats: Scout(sight: 6)); // sees (23, 23), not the anchor
        world.Step();

        Assert.False(world.IsCellVisible(1, 20, 20));
        Assert.True(world.IsVisibleTo(1, depot));
    }

    [Fact]
    public void Automatic_targeting_needs_the_target_in_sight()
    {
        // A long-range gun on a short-sighted platform cannot fire at an enemy 10 cells away on its own...
        var world = World();
        var artillery = world.SpawnUnit("ARTY", 1, FixVec2.CellCenter(10, 10), stats: Scout(sight: 4, Fix.Zero, Gun(12)));
        var target = world.SpawnUnit("TARGET", 2, FixVec2.CellCenter(20, 10), stats: Scout(sight: 4, Fix.Zero));
        var log = new List<SimEvent>();
        Run(world, 5 * SimWorld.TicksPerSecond, log);
        Assert.DoesNotContain(log, e => e is WeaponFired f && f.UnitId == artillery.Id);

        // ...until a spotter of the same side sees it.
        world.SpawnUnit("SPOTTER", 1, FixVec2.CellCenter(16, 12), stats: Scout(sight: 6));
        Run(world, 10 * SimWorld.TicksPerSecond, log);
        Assert.Contains(log, e => e is WeaponFired f && f.UnitId == artillery.Id);
        Assert.Null(world.Find(target.Id));
    }

    [Fact]
    public void Attack_order_on_a_hidden_target_goes_to_its_last_seen_position_and_gives_up_there()
    {
        var world = World();
        var hunter = world.SpawnUnit("HUNTER", 1, FixVec2.CellCenter(5, 5), stats: Scout(sight: 5, Fix.FromInt(2), Gun(4)));
        var runner = world.SpawnUnit("RUNNER", 2, FixVec2.CellCenter(25, 5), stats: Scout(sight: 4, Fix.FromInt(6)));
        world.Step();
        Assert.False(world.IsVisibleTo(1, runner));

        world.Issue(new AttackCommand(1, [hunter.Id], runner.Id));
        world.Issue(new MoveCommand(2, [runner.Id], 35, 35));
        Run(world, 25 * SimWorld.TicksPerSecond);

        Assert.True(runner.IsAlive);
        Assert.Equal(UnitOrder.Idle, hunter.Order);
        Assert.Equal(0, hunter.AttackOrderTargetId);
        Assert.True((hunter.Position - FixVec2.CellCenter(25, 5)).Length <= Fix.FromInt(1));
    }

    [Fact]
    public void Script_reveals_show_an_area_for_a_while()
    {
        var world = World();
        world.SpawnUnit("OWN", 1, FixVec2.CellCenter(2, 2), stats: Scout(sight: 3));
        world.ScriptShowArea(1 << 1, 30, 30, 4, ticks: 2 * SimWorld.TicksPerSecond);
        world.Step();

        Assert.True(world.IsCellVisible(1, 30, 30));
        Assert.True(world.IsCellVisible(1, 34, 30));
        Assert.False(world.IsCellVisible(2, 30, 30));

        Run(world, 3 * SimWorld.TicksPerSecond);
        Assert.False(world.IsCellVisible(1, 30, 30));
        Assert.True(world.IsExplored(1, 30, 30));

        world.ScriptShowArea(1 << 1, 10, 30, 2);
        world.Step();
        Assert.True(world.IsCellVisible(1, 10, 30));
        world.ScriptHideArea(1 << 1, 10, 30);
        world.Step();
        Assert.False(world.IsCellVisible(1, 10, 30));
    }

    [Fact]
    public void Vision_is_identical_across_runs()
    {
        static (ulong Hash, int Visible) Battle()
        {
            var world = World();
            for (var i = 0; i < 6; i++)
            {
                world.SpawnUnit("A", 1, FixVec2.CellCenter(4 + i, 4), stats: Scout(sight: 6, Fix.FromInt(2), Gun(5)));
                world.SpawnUnit("B", 2, FixVec2.CellCenter(30 + i, 30), stats: Scout(sight: 6, Fix.FromInt(2), Gun(5)));
            }

            world.Issue(new AttackMoveCommand(1, world.Units.Where(u => u.Owner == 1).Select(u => u.Id).ToList(), 32, 32));
            Run(world, 1200);
            var visible = 0;
            for (var y = 0; y < 40; y++)
            {
                for (var x = 0; x < 40; x++)
                    visible += world.IsCellVisible(1, x, y) ? 1 : 0;
            }

            return (world.StateHash(), visible);
        }

        Assert.Equal(Battle(), Battle());
    }
}
