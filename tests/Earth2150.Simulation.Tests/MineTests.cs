using System.Text.Json;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Replay;
using Earth2150.Simulation.Units;
using Xunit;

namespace Earth2150.Simulation.Tests;

/// <summary>Minelayers laying mines, mines going off, minelayers uncovering mines, resupply (SimWorld.Mines).</summary>
public class MineTests
{
    // EDMINE: 1000 damage, NoShield (passes shields, armour counts), 50 credits.
    private static readonly MineStats MineRules = new("EDMINE", 1000, ShieldPiercing: true, Cost: 50, Mesh: "EDWMI");

    private static UnitStats Sapper(int mines = 10, int down = 51, int up = 50) => new()
    {
        MaxHp = 600, Armor = 25, Speed = Fix.FromInt(4), Military = true, Sapper = new SapperStats(MineRules, mines, LookRange: 1, DownTicks: down, UpTicks: up),
    };

    private static UnitStats Tank(int hp = 900, int armor = 25, bool triggers = true) =>
        new() { MaxHp = hp, Armor = armor, Speed = Fix.FromInt(2), TriggersMines = triggers };

    private static UnitStats SupplyCentre() => new() { MaxHp = 2400, Speed = Fix.Zero, Structure = new StructureStats { Role = StructureRole.SupplyCenter } };

    private static SimWorld World(ulong seed = 31) =>
        new(new NavGrid(64, 64), seed) { StatsResolver = b => b switch { "SAPPER" => Sapper(), "FAST" => Sapper(100, 3, 2), _ => Tank() } };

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

    private static List<SimEvent> RunUntil(SimWorld world, Func<bool> done, int limit = 20000)
    {
        var log = new List<SimEvent>();
        for (var i = 0; i < limit && !done(); i++)
        {
            world.Step();
            log.AddRange(world.Events);
        }

        Assert.True(done(), "the scenario did not finish");
        return log;
    }

    // ---------------------------------------------------------------- patterns

    [Fact]
    public void Lines_are_four_connected_cells_from_start_to_end()
    {
        Assert.Equal(new[] { (0, 0), (1, 0), (2, 0), (3, 0), (4, 0) }, SimWorld.MineLine((0, 0), (4, 0)));
        Assert.Equal(new[] { (5, 5) }, SimWorld.MineLine((5, 5), (5, 5)));
        var diagonal = SimWorld.MineLine((0, 0), (3, 3));
        Assert.Equal((0, 0), diagonal[0]);
        Assert.Equal((3, 3), diagonal[^1]);
        Assert.Equal(7, diagonal.Count); // a step to the side at every diagonal: no gaps a unit could slip through
        for (var i = 1; i < diagonal.Count; i++)
            Assert.Equal(1, System.Math.Abs(diagonal[i].X - diagonal[i - 1].X) + System.Math.Abs(diagonal[i].Y - diagonal[i - 1].Y));
        Assert.Equal(diagonal.Count, diagonal.Distinct().Count());
    }

    [Fact]
    public void Areas_are_ploughed_from_the_nearest_corner_along_the_longer_side()
    {
        var world = World();
        var sapper = world.SpawnUnit("SAPPER", 1, FixVec2.CellCenter(9, 9), stats: Sapper());
        Assert.Equal(new[] { (10, 10), (11, 10), (12, 10), (12, 11), (11, 11), (10, 11), (10, 12), (11, 12), (12, 12) },
            world.PlanMines(sapper, MinePattern.Close, (10, 10), (12, 12)));

        // From the far corner, an area higher than wide: columns, starting at (12, 15) upwards.
        var other = world.SpawnUnit("SAPPER", 1, FixVec2.CellCenter(14, 18), stats: Sapper());
        var column = world.PlanMines(other, MinePattern.Close, (10, 10), (12, 15));
        Assert.Equal((12, 15), column[0]);
        Assert.Equal((12, 14), column[1]);
        Assert.Equal((12, 10), column[5]);
        Assert.Equal((11, 10), column[6]);
        Assert.Equal(18, column.Count);
    }

    [Fact]
    public void The_medium_field_is_a_chessboard()
    {
        var world = World();
        var sapper = world.SpawnUnit("SAPPER", 1, FixVec2.CellCenter(9, 9), stats: Sapper());
        var cells = world.PlanMines(sapper, MinePattern.Medium, (10, 10), (14, 12));
        Assert.Equal(new[] { (10, 10), (12, 10), (14, 10), (13, 11), (11, 11), (10, 12), (12, 12), (14, 12) }, cells);
        Assert.All(cells, c => Assert.Equal(0, (c.X + c.Y) % 2));
    }

    [Fact]
    public void Points_on_blocked_ground_or_under_other_units_are_skipped()
    {
        var nav = new NavGrid(64, 64);
        nav.Occupy(11, 10, true);
        var world = new SimWorld(nav, 3);
        var sapper = world.SpawnUnit("SAPPER", 1, FixVec2.CellCenter(9, 10), stats: Sapper());
        world.SpawnUnit("TANK", 2, FixVec2.CellCenter(13, 10), stats: Tank());
        Assert.Equal(new[] { (10, 10), (12, 10), (14, 10) }, world.PlanMines(sapper, MinePattern.Line, (10, 10), (14, 10)));
    }

    [Fact]
    public void The_preview_under_the_fog_judges_by_what_the_player_knows()
    {
        // The HUD's preview with SiteKnowledge (docs/roadmap/interface.md "Building placement", under the fog of war): a unit or
        // building out of sight does not shape it, land never explored drops out; the order's own plan reads the map.
        const int me = 1, enemy = 2;
        var world = World();
        var known = new SiteKnowledge();
        void Step(int ticks)
        {
            for (var i = 0; i < ticks; i++)
            {
                world.Step();
                known.Follow(world, me);
            }
        }

        var sapper = world.SpawnUnit("FAST", me, FixVec2.CellCenter(5, 5), stats: Sapper(10, 3, 2));
        world.ScriptShowArea(1 << me, 40, 40, 6, 10);
        Step(30);
        Assert.True(world.IsExplored(me, 40, 40));
        Assert.False(world.IsCellVisible(me, 40, 40));
        Assert.False(world.IsExplored(me, 52, 40));

        var tank = world.SpawnUnit("TANK", enemy, FixVec2.CellCenter(41, 40), stats: Tank());
        world.SpawnStructure("CENTRE", enemy, (43, 40), 0, SupplyCentre(), [(43, 40)]);
        Step(5);
        Assert.Equal(new[] { (38, 40), (39, 40), (40, 40), (42, 40), (44, 40) }, world.PlanMines(sapper, MinePattern.Line, (38, 40), (44, 40)));
        Assert.Equal(7, world.PlanMines(sapper, MinePattern.Line, (38, 40), (44, 40), known: known).Count);
        Assert.Equal(9, world.PlanMines(sapper, MinePattern.Close, (40, 39), (42, 41), known: known).Count);
        Assert.Contains((52, 40), world.PlanMines(sapper, MinePattern.Line, (38, 40), (52, 40)));
        var mist = world.PlanMines(sapper, MinePattern.Line, (38, 40), (52, 40), known: known);
        Assert.All(mist, c => Assert.True(world.IsExplored(me, c.X, c.Y), $"{c} never explored"));
        Assert.Empty(world.PlanMines(sapper, MinePattern.Point, (52, 40), (52, 40), known: known));
        Assert.Equal(new[] { (52, 40) }, world.PlanMines(sapper, MinePattern.Point, (52, 40), (52, 40)));

        // In sight, the tank and the building count; the building stays known once the sight is gone, the tank does not.
        world.ScriptShowArea(1 << me, 41, 40, 4, 40);
        Step(20);
        Assert.Equal(world.PlanMines(sapper, MinePattern.Line, (38, 40), (44, 40)), world.PlanMines(sapper, MinePattern.Line, (38, 40), (44, 40), known: known));
        Assert.Equal(world.PlanMines(sapper, MinePattern.Medium, (39, 38), (43, 42)), world.PlanMines(sapper, MinePattern.Medium, (39, 38), (43, 42), known: known));
        Step(60);
        Assert.False(world.IsCellVisible(me, 41, 40));
        Assert.True(tank.IsAlive);
        Assert.Equal(new[] { (38, 40), (39, 40), (40, 40), (41, 40), (42, 40), (44, 40) },
            world.PlanMines(sapper, MinePattern.Line, (38, 40), (44, 40), known: known));

        // The order is planned by the map, whatever the player knows.
        world.Issue(new LayMinesCommand(me, [sapper.Id], MinePattern.Line, 38, 40, 44, 40));
        var issued = world.Tick;
        RunUntil(world, () => world.Tick > issued + 5 && sapper.Order == UnitOrder.Idle);
        Assert.Equal(new[] { (38, 40), (39, 40), (40, 40), (42, 40), (44, 40) }, world.Mines.Select(m => (m.X, m.Y)).Order().ToArray());
    }

    [Fact]
    public void The_preview_below_the_surface_refuses_land_never_explored_there()
    {
        // The explored check keeps the mist out of the preview below the surface; a cell explored on the surface alone must not count.
        const int me = 1;
        var world = World();
        world.SetUnderground(new NavGrid(64, 64));
        var known = new SiteKnowledge();
        var sapper = world.SpawnUnit("FAST", me, FixVec2.CellCenter(5, 5), stats: Sapper(10, 3, 2), layer: SimWorld.UndergroundLayer);
        world.ScriptShowArea(1 << me, 40, 40, 6, 10, SimWorld.UndergroundLayer);
        world.ScriptShowArea(1 << me, 52, 40, 2, 10);
        for (var i = 0; i < 30; i++)
        {
            world.Step();
            known.Follow(world, me);
        }

        Assert.True(world.IsExplored(me, 40, 40, SimWorld.UndergroundLayer));
        Assert.True(known.IsExplored(52, 40));
        Assert.False(known.IsExplored(52, 40, SimWorld.UndergroundLayer));

        var map = world.PlanMines(sapper, MinePattern.Line, (38, 40), (52, 40), SimWorld.UndergroundLayer);
        var mist = world.PlanMines(sapper, MinePattern.Line, (38, 40), (52, 40), SimWorld.UndergroundLayer, known: known);
        Assert.Contains((52, 40), map);
        Assert.NotEmpty(mist);
        Assert.DoesNotContain((52, 40), mist);
        Assert.All(mist, c => Assert.True(world.IsExplored(me, c.X, c.Y, SimWorld.UndergroundLayer), $"{c} never explored below"));
    }

    [Fact]
    public void A_tunnel_dug_out_of_sight_before_the_copy_began_is_rock_to_the_mine_preview_until_seen()
    {
        // The copy starts afresh after a load or a switch of the watched player: a cell out of sight takes the ground as the level
        // had it, so a tunnel the enemy dug there (explored before, as rock) gives nothing away; one in sight is as it is.
        const int me = 1, enemy = 2;
        var rock = new NavGrid(64, 64, NavGrid.Blocked);
        for (var x = 36; x <= 40; x++)
            rock.SetTerrainCost(x, 40, NavGrid.Normal);
        rock.SetTerrainCost(5, 5, NavGrid.Normal);
        var world = World();
        world.SetUnderground(rock);
        var sapper = world.SpawnUnit("FAST", me, FixVec2.CellCenter(5, 5), stats: Sapper(100, 3, 2), layer: SimWorld.UndergroundLayer);
        var digger = world.SpawnUnit("DIGGER", enemy, FixVec2.CellCenter(40, 40), stats: new UnitStats
        {
            MaxHp = 1800, CanBuild = true, Speed = Fix.FromInt(3), Builder = new BuilderStats { TunnelId = 36, TunnelTicks = 1 },
        }, layer: SimWorld.UndergroundLayer);

        // The player explores the rock, which then goes out of sight; the enemy digs five cells into it.
        world.ScriptShowArea(1 << me, 43, 40, 6, 10, SimWorld.UndergroundLayer);
        Run(world, 30);
        world.Issue(new DigTunnelCommand(enemy, [digger.Id], (41, 40), (45, 40)));
        RunUntil(world, () => world.Underground.IsPassable(45, 40));

        // Only the last cell is in sight when the copy begins.
        world.ScriptShowArea(1 << me, 45, 40, 1, 600, SimWorld.UndergroundLayer);
        var known = new SiteKnowledge();
        for (var i = 0; i < 3; i++)
        {
            world.Step();
            known.Follow(world, me);
        }

        Assert.True(world.Underground.IsPassable(41, 40), "the tunnel is dug");
        Assert.True(known.IsExplored(41, 40, SimWorld.UndergroundLayer));
        Assert.False(world.IsCellVisible(me, 41, 40, SimWorld.UndergroundLayer));
        Assert.True(world.IsCellVisible(me, 45, 40, SimWorld.UndergroundLayer));

        Assert.Empty(world.PlanMines(sapper, MinePattern.Point, (41, 40), (41, 40), SimWorld.UndergroundLayer, known: known));
        Assert.Equal(new[] { (45, 40) }, world.PlanMines(sapper, MinePattern.Point, (45, 40), (45, 40), SimWorld.UndergroundLayer, known: known));
        Assert.Equal(new[] { (41, 40) }, world.PlanMines(sapper, MinePattern.Point, (41, 40), (41, 40), SimWorld.UndergroundLayer));
    }

    [Fact]
    public void The_quarter_field_takes_cells_at_random_but_never_skips_more_than_three_in_a_row()
    {
        var world = World();
        var sapper = world.SpawnUnit("FAST", 1, FixVec2.CellCenter(9, 9), stats: Sapper(100, 3, 2));
        var order = world.PlanMines(sapper, MinePattern.Close, (10, 10), (17, 15));
        world.Issue(new LayMinesCommand(1, [sapper.Id], MinePattern.Far, 10, 10, 17, 15));
        RunUntil(world, () => world.Tick > 5 && sapper.Order == UnitOrder.Idle);
        var laid = world.Mines.Select(m => (m.X, m.Y)).ToHashSet();
        Assert.InRange(laid.Count, order.Count / 4, order.Count * 3 / 4);
        var skipped = 0;
        foreach (var cell in order.Skip(1))
        {
            skipped = laid.Contains(cell) ? 0 : skipped + 1;
            Assert.True(skipped <= 3 || cell == order[^1], $"more than three cells skipped before {cell}");
        }
    }

    // ---------------------------------------------------------------- laying

    [Fact]
    public void A_minelayer_lays_a_line_mine_by_mine_and_waits_for_supply_when_empty()
    {
        var world = World();
        var sapper = world.SpawnUnit("SAPPER", 1, FixVec2.CellCenter(10, 10), stats: Sapper(mines: 2));
        world.Issue(new LayMinesCommand(1, [sapper.Id], MinePattern.Line, 12, 10, 14, 10));
        var log = RunUntil(world, () => sapper.MineWork == MineWork.Waiting);

        var laid = log.OfType<MineLaid>().ToList();
        Assert.Equal(2, laid.Count);
        Assert.Equal(new[] { (12, 10), (13, 10) }, laid.Select(m => (m.X, m.Y)));
        Assert.Equal(0, sapper.Mines);
        Assert.True(sapper.SupplyRequested);
        Assert.True(SimWorld.WantsSupply(sapper));
        Assert.Equal((14, 10), sapper.MinePoint);
        // The put animation: the mine leaves the minelayer 51 ticks in, the arm is up again 50 ticks later.
        var second = laid[1].Tick - laid[0].Tick;
        Assert.InRange(second, 101, 140);
        Assert.Equal(2, world.Mines.Count);
        Assert.All(world.Mines, m => Assert.Equal(1, m.Owner));
    }

    [Fact]
    public void A_cell_holds_one_mine_and_other_orders_stop_the_minelayer()
    {
        var world = World();
        var sapper = world.SpawnUnit("FAST", 1, FixVec2.CellCenter(10, 10), stats: Sapper(100, 3, 2));
        Assert.NotNull(world.PlaceMine(MineRules, 1, 12, 10));
        Assert.Null(world.PlaceMine(MineRules, 1, 12, 10));
        world.Issue(new LayMinesCommand(1, [sapper.Id], MinePattern.Line, 11, 10, 13, 10));
        RunUntil(world, () => world.Mines.Count == 3);
        Assert.Equal(98, sapper.Mines); // (12, 10) already had one

        world.Issue(new LayMinesCommand(1, [sapper.Id], MinePattern.Close, 20, 20, 25, 25));
        Run(world, 5);
        Assert.Equal(UnitOrder.LayMines, sapper.Order);
        world.Issue(new StopCommand(1, [sapper.Id]));
        Run(world, 2);
        Assert.Equal(MineWork.None, sapper.MineWork);
        Assert.Null(sapper.MinePoint);
    }

    [Fact]
    public void Mine_legen_adds_points_to_the_list()
    {
        var world = World();
        var sapper = world.SpawnUnit("FAST", 1, FixVec2.CellCenter(10, 10), stats: Sapper(100, 3, 2));
        world.Issue(new LayMinesCommand(1, [sapper.Id], MinePattern.Point, 14, 10, 14, 10));
        world.Issue(new LayMinesCommand(1, [sapper.Id], MinePattern.Point, 14, 14, 14, 14));
        world.Issue(new LayMinesCommand(1, [sapper.Id], MinePattern.Point, 10, 14, 10, 14));
        RunUntil(world, () => world.Mines.Count == 3 && sapper.Order == UnitOrder.Idle);
        Assert.Equal(new[] { (14, 10), (14, 14), (10, 14) }, world.Mines.Select(m => (m.X, m.Y)));
    }

    // ---------------------------------------------------------------- triggering

    [Fact]
    public void An_enemy_driving_over_a_mine_takes_its_damage_through_armour_but_past_shields()
    {
        var world = World();
        world.PlaceMine(MineRules, 1, 20, 20);
        var tank = world.SpawnUnit("TANK", 2, FixVec2.CellCenter(16, 20), stats: Tank(hp: 900, armor: 25));
        world.FitShield(tank, new ShieldStats { Id = "SHIELD", Max = 600, RegenTicks = 100000 });
        world.Issue(new MoveCommand(2, [tank.Id], 24, 20));
        var log = RunUntil(world, () => world.Mines.Count == 0, 400);
        Assert.Equal(900 - 1000 * 75 / 100, tank.Hp);
        Assert.Equal(600, tank.Shield); // NoShield: the shield does not take it
        Assert.Contains(log, e => e is MineExploded { X: 20, Y: 20, Owner: 1 } x && x.VictimId == tank.Id);
    }

    [Fact]
    public void Own_hovering_and_flying_units_do_not_set_mines_off()
    {
        var world = World();
        world.PlaceMine(MineRules, 1, 20, 20);
        world.PlaceMine(MineRules, 1, 20, 24);
        world.PlaceMine(MineRules, 1, 20, 28);
        var own = world.SpawnUnit("TANK", 1, FixVec2.CellCenter(16, 20), stats: Tank());
        var hover = world.SpawnUnit("TANK", 2, FixVec2.CellCenter(16, 24), stats: Tank(triggers: false));
        var air = world.SpawnUnit("TANK", 2, FixVec2.CellCenter(16, 28), stats: new UnitStats { MaxHp = 900, Speed = Fix.FromInt(2), Movement = MovementClass.Air });
        world.Issue(new MoveCommand(1, [own.Id], 24, 20));
        world.Issue(new MoveCommand(2, [hover.Id], 24, 24));
        world.Issue(new MoveCommand(2, [air.Id], 24, 28));
        Run(world, 300);
        Assert.Equal(3, world.Mines.Count);
        Assert.Equal(900, own.Hp);
        Assert.Equal(900, hover.Hp);
        Assert.Equal(900, air.Hp);
    }

    [Fact]
    public void A_mine_kill_counts_for_its_owner_in_the_statistics_but_gives_no_experience()
    {
        var world = World();
        var sapper = world.SpawnUnit("SAPPER", 1, FixVec2.CellCenter(5, 5), stats: Sapper());
        world.PlaceMine(MineRules, 1, 20, 20);
        var weak = world.SpawnUnit("TANK", 2, FixVec2.CellCenter(18, 20), stats: Tank(hp: 300));
        world.Issue(new MoveCommand(2, [weak.Id], 24, 20));
        RunUntil(world, () => !weak.IsAlive, 400);
        Run(world, 1);
        Assert.Equal(1, world.StatisticsOf(1).UnitsDestroyedOf(2));
        Assert.Equal(0, sapper.Kills);
    }

    [Fact]
    public void Area_hits_of_an_enemy_destroy_mines_and_count_as_kills()
    {
        var world = World();
        world.PlaceMine(MineRules, 1, 20, 20);
        var artillery = new WeaponStats { Id = "ART", Range = Fix.FromInt(10), Damage = 50, ShootDelay = 400, AreaRadius = Fix.FromInt(3), ShieldPiercing = true };
        var gunner = world.SpawnUnit("ART", 2, FixVec2.CellCenter(13, 20), stats: new UnitStats { MaxHp = 500, Speed = Fix.Zero, Weapons = [artillery] });
        world.SpawnUnit("TANK", 1, FixVec2.CellCenter(21, 20), stats: new UnitStats { MaxHp = 1_000_000, Speed = Fix.Zero, TriggersMines = false });
        var log = Run(world, 30);
        Assert.Empty(world.Mines);
        Assert.Contains(log, e => e is MineExploded { VictimId: 0 });
        Assert.Equal(1, gunner.Kills);
    }

    // ---------------------------------------------------------------- seeing mines

    [Fact]
    public void Mines_are_hidden_from_enemies_until_a_minelayer_uncovers_them()
    {
        var world = World();
        var mine = world.PlaceMine(MineRules, 1, 20, 20)!;
        Assert.True(world.IsMineVisibleTo(1, mine));
        Assert.False(world.IsMineVisibleTo(2, mine));
        var distant = world.SpawnUnit("SAPPER", 2, FixVec2.CellCenter(40, 40), stats: Sapper());
        Run(world, 1);
        Assert.False(world.IsMineVisibleTo(2, mine)); // out of reach
        var near = world.SpawnUnit("SAPPER", 2, FixVec2.CellCenter(22, 21), stats: Sapper());
        Run(world, SimWorld.MineDetectInterval);
        Assert.True(world.IsMineVisibleTo(2, mine));
        Assert.False(world.IsMineVisibleTo(3, mine));

        world.ScriptKillUnit(near.Id);
        Run(world, 3 * SimWorld.BannerInterval); // uncovered for 21 to 42 ticks after the last look
        Assert.False(world.IsMineVisibleTo(2, mine));
        Assert.True(distant.IsAlive);
    }

    // ---------------------------------------------------------------- supply

    [Fact]
    public void Supply_centres_refill_mines_at_the_mines_price()
    {
        var world = World();
        world.SetMoney(1, 1000);
        world.SpawnStructure("EDBAB", 1, (20, 20), 0, SupplyCentre(), [(20, 20), (21, 20), (20, 21), (21, 21)]);
        var sapper = world.SpawnUnit("SAPPER", 1, FixVec2.CellCenter(22, 22), stats: Sapper());
        // A transporter brings the mines (issue #6: nobody reloads by standing next to a supply centre).
        world.SpawnUnit("EDUAS1", 1, FixVec2.CellCenter(18, 18), stats: new UnitStats
        {
            MaxHp = 900, Speed = Fix.FromInt(4), Movement = MovementClass.Air, Supply = new SupplyStats { Capacity = 500, PutTicks = 32, LoadTicks = 32 },
        });
        Assert.Equal(10, sapper.Mines);
        Assert.Equal((10, 10), SimWorld.AmmoOf(sapper));
        world.Issue(new LayMinesCommand(1, [sapper.Id], MinePattern.Line, 30, 30, 39, 30));
        RunUntil(world, () => sapper.Mines == 0);
        world.Issue(new MoveCommand(1, [sapper.Id], 22, 22));
        RunUntil(world, () => sapper.Mines == 10, 3000);
        Assert.Equal(1000 - 10 * 50, world.Player(1).Money);
        Assert.False(sapper.SupplyRequested);
    }

    // ---------------------------------------------------------------- determinism

    private static (SimWorld World, Unit Sapper) Scenario()
    {
        var world = World(seed: 99);
        var sapper = world.SpawnUnit("SAPPER", 1, FixVec2.CellCenter(10, 10), stats: Sapper());
        var raider = world.SpawnUnit("TANK", 2, FixVec2.CellCenter(30, 13), stats: Tank());
        world.Issue(new LayMinesCommand(1, [sapper.Id], MinePattern.Far, 12, 10, 18, 16));
        world.Step();
        world.Issue(new MoveCommand(2, [raider.Id], 11, 13));
        return (world, sapper);
    }

    [Fact]
    public void Mine_laying_and_triggering_hash_alike_in_two_runs_and_after_a_snapshot()
    {
        var (a, _) = Scenario();
        var (b, _) = Scenario();
        for (var i = 0; i < 700; i++)
        {
            a.Step();
            b.Step();
        }

        Assert.Equal(a.StateHash(), b.StateHash());
        Assert.NotEmpty(a.Mines);

        var json = JsonSerializer.Serialize(a.CaptureSnapshot());
        var restored = World(seed: 99);
        restored.ApplySnapshot(JsonSerializer.Deserialize<WorldSnapshot>(json)!);
        Assert.Equal(a.StateHash(), restored.StateHash());
        for (var i = 0; i < 1200; i++)
        {
            a.Step();
            restored.Step();
        }

        Assert.Equal(a.StateHash(), restored.StateHash());
        Assert.Equal(a.Mines.Select(m => (m.X, m.Y)), restored.Mines.Select(m => (m.X, m.Y)));
    }

    [Fact]
    public void The_mine_order_round_trips_through_the_replay_codec()
    {
        var command = new LayMinesCommand(2, [5, 7], MinePattern.Medium, 1, 2, 3, 4, 1);
        var read = Assert.IsType<LayMinesCommand>(CommandCodec.FromJson(CommandCodec.ToJson(command)));
        Assert.Equal(command.UnitIds, read.UnitIds);
        Assert.Equal(command with { UnitIds = read.UnitIds }, read);
    }
}
