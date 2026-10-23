using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;
using Xunit;

namespace Earth2150.Simulation.Tests;

/// <summary>
/// Weapon range and the line of fire as the original measures them (SimWorld.LineOfFire, docs/formats/PAR.md "Combat
/// model"): range from the barrel to the aim point with the original's octagonal distance in space, buildings aimed at
/// their nearest hit-target marker, and direct-fire weapons holding fire while the ground is in the way.
/// </summary>
public class LineOfFireTests
{
    private const int Size = 40;

    private static WeaponStats Laser(int range = 6, bool lineOfFire = true, bool flat = false) => new()
    {
        Id = "TESTLASER", Range = Fix.FromInt(range), Damage = 50, ShootDelay = 10, Energy = true,
        MountHeight = Fix.FromRatio(1, 5), LineOfFire = lineOfFire, FlatRange = flat,
    };

    private static UnitStats Tank(params WeaponStats[] weapons) =>
        new() { MaxHp = 200, Weapons = weapons, AimPoints = [new AimPoint(Fix.Zero, Fix.Zero, Fix.FromRatio(1, 10))] };

    /// <summary>A unit that cannot move: it only fires (never closes in).</summary>
    private static UnitStats Emplacement(params WeaponStats[] weapons) =>
        new() { MaxHp = 200, Speed = Fix.Zero, Weapons = weapons, AimPoints = [new AimPoint(Fix.Zero, Fix.Zero, Fix.FromRatio(1, 10))] };

    /// <summary>A world whose ground follows <paramref name="height"/> (cells at a vertex), all of it passable.</summary>
    private static SimWorld World(Func<int, int, double>? height = null)
    {
        var world = new SimWorld(new NavGrid(Size, Size), seed: 11);
        if (height == null)
            return world;
        var heights = new int[(Size + 1) * (Size + 1)];
        for (var y = 0; y <= Size; y++)
        {
            for (var x = 0; x <= Size; x++)
                heights[y * (Size + 1) + x] = (int)System.Math.Round(height(x, y) * 256);
        }

        world.Heights = new TerrainHeights(Size + 1, Size + 1, heights);
        return world;
    }

    /// <summary>A ridge 2 cells high along y at x = 15, its sides one cell down per cell (from x = 13 to 17).</summary>
    private static double Ridge(int x, int y) => System.Math.Max(0, 2 - System.Math.Abs(x - 15));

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

    private static bool Fired(IEnumerable<SimEvent> log, Unit unit) => log.Any(e => e is WeaponFired f && f.UnitId == unit.Id);

    [Fact]
    public void Octagonal_distance_is_the_originals_integer_approximation()
    {
        // Largest + half the middle + a quarter of the smallest (in space), largest + half the other (on the ground).
        Assert.Equal(Fix.FromRatio(11, 2), SimWorld.OctagonalDistance(Fix.FromInt(3), Fix.FromInt(-4)));
        Assert.Equal(Fix.FromInt(6), SimWorld.OctagonalDistance(Fix.FromInt(4), Fix.FromInt(4)));
        Assert.Equal(Fix.FromInt(7), SimWorld.OctagonalDistance(Fix.FromInt(6), Fix.Zero, Fix.FromInt(-2)));
        Assert.Equal(Fix.FromRatio(25, 4), SimWorld.OctagonalDistance(Fix.FromInt(1), Fix.FromInt(4), Fix.FromInt(4)));
        // Never shorter than the true distance, at most 12 % longer.
        foreach (var (dx, dy) in new[] { (5, 3), (6, 1), (2, 2), (6, 0) })
        {
            var exact = System.Math.Sqrt(dx * dx + dy * dy);
            var octagonal = SimWorld.OctagonalDistance(Fix.FromInt(dx), Fix.FromInt(dy)).ToFloat();
            Assert.InRange(octagonal, exact - 1e-6, exact * 1.12);
        }
    }

    [Theory]
    [InlineData(5, 0, true)]
    [InlineData(4, 3, true)] // 4 + 1.5 = 5.5
    [InlineData(5, 3, false)] // 5.83 by Pythagoras, but 5 + 1.5 = 6.5 for the original
    [InlineData(6, 0, false)] // the barrel 0.1 cells above the aim point: 6 + 0.05
    [InlineData(4, 4, false)] // 4 + 2 + 0.1 / 4
    [InlineData(7, 0, false)]
    public void Range_is_measured_like_the_original(int dx, int dy, bool fires)
    {
        var world = World();
        var shooter = world.SpawnUnit("A", 1, FixVec2.CellCenter(10, 10), stats: Emplacement(Laser()));
        world.SpawnUnit("B", 2, FixVec2.CellCenter(10 + dx, 10 + dy), stats: Tank());
        var log = Run(world, 30); // time to turn the turret
        Assert.Equal(fires, Fired(log, shooter));
    }

    [Fact]
    public void Height_difference_counts_towards_the_range()
    {
        // A target 3 cells up a plateau, 5 cells away: 5 + 3 / 2 = 6.5 > 6 (in space); on flat ground it is in range.
        var world = World((x, _) => x >= 13 ? 3 : 0);
        var shooter = world.SpawnUnit("A", 1, FixVec2.CellCenter(8, 10), stats: Tank(Laser(lineOfFire: false)));
        var target = world.SpawnUnit("B", 2, FixVec2.CellCenter(13, 10), stats: Tank());
        Assert.False(world.InWeaponRange(shooter, shooter.Weapons[0].Stats, target));
        Assert.True(World().InWeaponRange(shooter, shooter.Weapons[0].Stats, target));

        // Bombs and sonic waves measure on the ground.
        var flat = world.SpawnUnit("C", 1, FixVec2.CellCenter(8, 12), stats: Tank(Laser(lineOfFire: false, flat: true)));
        var level = world.SpawnUnit("D", 2, FixVec2.CellCenter(13, 12), stats: Tank());
        Assert.True(world.InWeaponRange(flat, flat.Weapons[0].Stats, level));
    }

    [Fact]
    public void Lasers_do_not_fire_through_a_hill()
    {
        var world = World(Ridge);
        var shooter = world.SpawnUnit("A", 1, FixVec2.CellCenter(12, 10), stats: Emplacement(Laser()));
        var target = world.SpawnUnit("B", 2, FixVec2.CellCenter(17, 10), stats: Tank());
        Assert.True(world.InWeaponRange(shooter, shooter.Weapons[0].Stats, target));
        Assert.False(world.HasLineOfFire(shooter, shooter.Weapons[0].Stats, target));
        var log = Run(world, 60);
        Assert.False(Fired(log, shooter));
        Assert.Equal(200, target.Hp);
    }

    [Fact]
    public void Weapons_that_need_no_line_of_fire_shoot_over_the_hill()
    {
        // Rockets, artillery and bombs: the original does not trace them in a straight line.
        var world = World(Ridge);
        var shooter = world.SpawnUnit("A", 1, FixVec2.CellCenter(12, 10), stats: Emplacement(Laser(lineOfFire: false)));
        world.SpawnUnit("B", 2, FixVec2.CellCenter(17, 10), stats: Tank());
        Assert.True(Fired(Run(world, 3), shooter));
    }

    [Fact]
    public void Small_bumps_do_not_block_the_line()
    {
        // Ground 0.1 cells higher between two units whose barrel and aim point stand only 0.2 and 0.1 above it.
        var world = World((x, _) => x is 14 or 15 ? 0.1 : 0);
        var shooter = world.SpawnUnit("A", 1, FixVec2.CellCenter(12, 10), stats: Tank(Laser()));
        var target = world.SpawnUnit("B", 2, FixVec2.CellCenter(17, 10), stats: Tank());
        Assert.True(world.HasLineOfFire(shooter, shooter.Weapons[0].Stats, target));
    }

    [Fact]
    public void An_attack_order_closes_in_until_the_line_is_clear()
    {
        var world = World(Ridge);
        var shooter = world.SpawnUnit("A", 1, FixVec2.CellCenter(12, 10), stats: Tank(Laser()));
        var target = world.SpawnUnit("B", 2, FixVec2.CellCenter(17, 10), stats: Tank());
        world.Issue(new AttackCommand(1, [shooter.Id], target.Id));
        var log = Run(world, 60 * SimWorld.TicksPerSecond);

        var first = log.OfType<WeaponFired>().First(f => f.UnitId == shooter.Id);
        Assert.True(first.From.X > Fix.FromInt(13)); // fired from the ridge or beyond, not from behind it
        Assert.Null(world.Find(target.Id));
    }

    [Fact]
    public void An_attack_on_a_target_up_a_cliff_ends_where_no_way_leads_closer()
    {
        // A plateau 3 cells high from x = 15, its edge a cliff the tank cannot climb; the target 2.5 cells behind the edge.
        var world = World((x, _) => x >= 15 ? 3 : 0);
        for (var y = 0; y < Size; y++)
            world.Nav.SetTerrainCost(14, y, NavGrid.Blocked);
        var shooter = world.SpawnUnit("A", 1, FixVec2.CellCenter(11, 10), stats: Tank(Laser()));
        var target = world.SpawnUnit("B", 2, FixVec2.CellCenter(17, 10), stats: Tank());
        world.Issue(new AttackCommand(1, [shooter.Id], target.Id));
        var gaveUp = false;
        var log = new List<SimEvent>();
        for (var i = 0; i < 30 * SimWorld.TicksPerSecond; i++)
        {
            world.Step();
            log.AddRange(world.Events);
            gaveUp |= shooter.Order != UnitOrder.Attack;
        }

        Assert.True(gaveUp); // at the foot of the cliff, in range but hidden: the attack ends instead of waiting for ever
        Assert.False(Fired(log, shooter)); // and nothing was fired through the cliff
        Assert.True(shooter.Position.X < Fix.FromInt(14));
        Assert.Equal(200, target.Hp);
    }

    [Fact]
    public void Idle_units_close_in_on_an_enemy_behind_a_hill()
    {
        var world = World(Ridge);
        var shooter = world.SpawnUnit("A", 1, FixVec2.CellCenter(12, 10), stats: Tank(Laser()));
        var target = world.SpawnUnit("B", 2, FixVec2.CellCenter(17, 10), stats: Tank());
        Run(world, 60 * SimWorld.TicksPerSecond);
        Assert.Null(world.Find(target.Id));
        Assert.True(shooter.IsAlive);
    }

    [Fact]
    public void A_tower_fires_at_the_enemy_it_can_see_over_the_nearer_one_behind_the_hill()
    {
        var world = World(Ridge);
        var tower = world.SpawnStructure("T", 1, (12, 10), 0, new UnitStats { MaxHp = 500, Weapons = [Laser()], Structure = new StructureStats() }, [(12, 10)]);
        var hidden = world.SpawnUnit("H", 2, FixVec2.CellCenter(17, 10), stats: Tank()); // 5 cells, behind the ridge
        var open = world.SpawnUnit("O", 2, FixVec2.CellCenter(12, 15), stats: Tank()); // 5 cells, open ground
        var log = Run(world, 30); // time to turn the turret
        var shots = log.OfType<WeaponFired>().Where(f => f.UnitId == tower.Id).ToList();
        Assert.NotEmpty(shots);
        Assert.All(shots, shot => Assert.Equal(open.Id, shot.TargetId));
        Assert.Equal(200, hidden.Hp);
    }

    [Fact]
    public void Buildings_are_aimed_at_their_nearest_hit_target_marker()
    {
        var world = World();
        // A 3x3 building: markers on its west, north and east sides (cells), turned a quarter (heading 90°).
        AimPoint[] markers = [new(Fix.FromInt(-1), Fix.Zero, Fix.Half), new(Fix.Zero, Fix.FromInt(-1), Fix.Half), new(Fix.FromInt(1), Fix.Zero, Fix.Half)];
        var stats = new UnitStats { MaxHp = 30000, Structure = new StructureStats(), AimPoints = markers };
        var building = world.SpawnStructure("BLD", 2, (20, 20), 16384, stats, [(19, 19), (20, 19), (21, 19), (19, 20), (20, 20), (21, 20), (19, 21), (20, 21), (21, 21)]);

        // Turned a quarter, (x, y) → (-y, x): the west marker (-1, 0) lies north (0, -1), the north one east (1, 0).
        var (north, height) = world.AimPointOf(FixVec2.CellCenter(20, 10), building);
        Assert.Equal(building.Position + new FixVec2(Fix.Zero, Fix.FromInt(-1)), north);
        Assert.Equal(Fix.Half, height);
        var (east, _) = world.AimPointOf(FixVec2.CellCenter(30, 20), building);
        Assert.Equal(building.Position + new FixVec2(Fix.FromInt(1), Fix.Zero), east);

        // Range to the marker: a laser 6.5 cells from the building's position, 5.5 from its east marker, fires.
        var shooter = world.SpawnUnit("A", 1, new FixVec2(building.Position.X + Fix.FromRatio(13, 2), building.Position.Y), heading: 32768,
            stats: Emplacement(Laser()));
        var shot = Run(world, 3).OfType<WeaponFired>().First(f => f.UnitId == shooter.Id);
        Assert.Equal(east, shot.To);
        Assert.Equal(building.Id, shot.TargetId);
    }

    [Fact]
    public void Shots_report_their_aim_point_and_height()
    {
        var world = World((_, _) => 1);
        var shooter = world.SpawnUnit("A", 1, FixVec2.CellCenter(10, 10), stats: Tank(Laser()));
        var target = world.SpawnUnit("B", 2, FixVec2.CellCenter(14, 10), stats: Tank());
        var log = Run(world, 3);
        var fired = log.OfType<WeaponFired>().First(f => f.UnitId == shooter.Id);
        Assert.Equal(target.Position, fired.To);
        Assert.Equal(Fix.FromRatio(1, 10), fired.ToHeight);
        var impact = log.OfType<ProjectileImpact>().First(i => i.ProjectileId == fired.ProjectileId);
        Assert.Equal(target.Id, impact.TargetId); // a direct hit, drawn on the target's body
        Assert.Equal(Fix.FromRatio(1, 10), impact.Height);
        Assert.Equal(Fix.One, world.SurfaceHeight(target.Position));
    }

    [Fact]
    public void Fights_over_hills_are_deterministic()
    {
        ulong Play()
        {
            var world = World((x, y) => System.Math.Max(0, 2 - System.Math.Abs(x - 15) - System.Math.Abs(y - 12) * 0.25));
            for (var i = 0; i < 4; i++)
            {
                world.SpawnUnit("A", 1, FixVec2.CellCenter(10, 8 + i * 2), stats: Tank(Laser()));
                world.SpawnUnit("B", 2, FixVec2.CellCenter(20, 8 + i * 2), stats: Tank(Laser(lineOfFire: false)));
            }

            Run(world, 40 * SimWorld.TicksPerSecond);
            return world.StateHash();
        }

        Assert.Equal(Play(), Play());
    }
}
