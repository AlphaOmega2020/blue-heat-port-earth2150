using System.Text.Json;
using Earth2150.Simulation.Economy;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;
using Xunit;

namespace Earth2150.Simulation.Tests;

/// <summary>
/// The end-of-game statistics (SimWorld.Statistics, PlayerStatistics): the original's score formula, what each event
/// counts, kills credited by the victim's owner (also from a shot of a shooter that is gone), snapshots, determinism and
/// that the counters stay out of the state hash.
/// </summary>
public class StatisticsTests
{
    private static readonly UnitStats Tank = new() { MaxHp = 200, Cost = 500, BuildTicks = 100 };

    private static readonly UnitStats Factory = new()
    {
        MaxHp = 2000, Cost = 1000, BuildTicks = 200, Speed = Fix.Zero,
        Structure = new StructureStats { Role = StructureRole.Factory },
    };

    private static readonly UnitStats Lab = new()
    {
        MaxHp = 1000, Cost = 800, BuildTicks = 40, Speed = Fix.Zero,
        Structure = new StructureStats { Role = StructureRole.ResearchCenter, Footprint = FootprintShape.Rect(2, 2) },
    };

    private static readonly UnitStats Builder = new() { MaxHp = 300, CanBuild = true, Speed = Fix.FromInt(3) };

    private static WeaponStats Cannon(int range = 6, int speedDivisor = 2) => new()
    {
        Id = "TESTGUN", Range = Fix.FromInt(range), Damage = 50, ShootDelay = 10, ProjectileSpeed = Fix.FromRatio(1, speedDivisor),
    };

    private static readonly UnitStats Gunner = new() { MaxHp = 2000, Weapons = [Cannon()] };
    private static readonly UnitStats Target = new() { MaxHp = 200 };

    private static SimWorld World(int money = 5000)
    {
        var world = new SimWorld(new NavGrid(48, 48), seed: 11)
        {
            StatsResolver = blueprint => blueprint switch
            {
                "FACTORY" => Factory,
                "LAB" => Lab,
                "BUILDER" => Builder,
                "GUNNER" => Gunner,
                "TARGET" => Target,
                _ => Tank,
            },
            ResearchCatalog = new Dictionary<int, ResearchDef>
            {
                [1] = new(1, "BASIC", 1000, 100, []),
                [2] = new(2, "ADVANCED", 2000, 200, [1]),
            },
        };
        world.SetMoney(1, money);
        return world;
    }

    private static List<(int X, int Y)> Square(int x, int y, int size = 3) =>
        Enumerable.Range(0, size * size).Select(i => (x + i % size, y + i / size)).ToList();

    private static void Run(SimWorld world, int ticks)
    {
        for (var i = 0; i < ticks; i++)
            world.Step();
    }

    /// <summary>Steps until a site of the type is up (a builder puts it up when it gets there); fails if it takes too long.</summary>
    private static Unit RunUntilSite(SimWorld world, string typeId, int maxTicks)
    {
        for (var i = 0; i < maxTicks; i++)
        {
            world.Step();
            var site = world.Units.FirstOrDefault(u => u.TypeId == typeId);
            if (site != null)
                return site;
        }

        throw new Xunit.Sdk.XunitException($"No {typeId} site went up in {maxTicks} ticks.");
    }

    [Fact]
    public void Score_follows_the_original_formula()
    {
        // 2 per unit built, 4 per building, 10 per research, 2 per other unit and 5 per other building destroyed, 1 per unit
        // received, 3 off per own object destroyed (Earth2150.exe 0x4C9540).
        Assert.Equal(20 + 20 + 30 + 8 + 5, PlayerStatistics.ComputeScore(10, 5, 3, 4, 1, 0, 0));
        // Destroyed more (6 + 2) than built (1): 4 more for each of the 7 beyond.
        Assert.Equal(2 + 12 + 10 - 3 + 2 + 4 * 7, PlayerStatistics.ComputeScore(1, 0, 0, 6, 2, 1, 2));
        Assert.Equal(-6, PlayerStatistics.ComputeScore(0, 0, 0, 0, 0, 2, 0));
        Assert.Equal(0, World().StatisticsOf(1).Score);
    }

    [Fact]
    public void Factory_units_count_with_their_price_and_a_cancel_books_it_back()
    {
        var world = World();
        var factory = world.SpawnStructure("FACTORY", 1, (20, 20), 0, Factory, Square(20, 20));
        world.Issue(new ProduceCommand(1, factory.Id, "TANK"));
        world.Issue(new ProduceCommand(1, factory.Id, "TANK"));
        Run(world, 1);
        Assert.Equal(500, world.StatisticsOf(1).UnitsCost); // paid when it starts, as in the original
        Assert.Equal(0, world.StatisticsOf(1).UnitsBuilt);

        Run(world, 260);
        var stats = world.StatisticsOf(1);
        Assert.Equal(2, stats.UnitsBuilt);
        Assert.Equal(1000, stats.UnitsCost);
        Assert.Equal(1000, stats.MoneySpent);

        world.Issue(new ProduceCommand(1, factory.Id, "TANK"));
        Run(world, 5);
        Assert.Equal(1500, world.StatisticsOf(1).UnitsCost);
        world.Issue(new CancelProductionCommand(1, factory.Id));
        Run(world, 1);
        Assert.Equal(1000, world.StatisticsOf(1).UnitsCost);
        Assert.Equal(2, world.StatisticsOf(1).UnitsBuilt);
        Assert.Equal(2 * 2, world.StatisticsOf(1).Score);
    }

    [Fact]
    public void Research_counts_when_done_and_its_cost_when_paid()
    {
        var world = World();
        world.SpawnStructure("LAB", 1, (10, 10), 0, Lab, Square(10, 10, 2));
        world.Issue(new ResearchCommand(1, 1));
        Run(world, 5);
        Assert.Equal(200, world.StatisticsOf(1).ResearchCost); // paid in parts: the first of five (SimWorld.ResearchPayment)
        Assert.Equal(0, world.StatisticsOf(1).Researches);
        Run(world, 110);
        Assert.Equal(1, world.StatisticsOf(1).Researches);
        Assert.Equal(1000, world.StatisticsOf(1).ResearchCost);

        world.Issue(new ResearchCommand(1, 2));
        Run(world, 5);
        Assert.Equal(1200, world.StatisticsOf(1).ResearchCost); // ADVANCED's first part: 2000 over 200 ticks in 20-tick steps
        world.Issue(new CancelResearchCommand(1));
        Run(world, 1);
        var stats = world.StatisticsOf(1);
        Assert.Equal(1000, stats.ResearchCost);
        Assert.Equal(1, stats.Researches);
        Assert.Equal(10, stats.Score);
    }

    [Fact]
    public void Sites_cost_when_placed_buildings_count_when_finished_and_selling_books_back()
    {
        var world = World();
        var builder = world.SpawnUnit("BUILDER", 1, FixVec2.CellCenter(5, 5), stats: Builder);
        world.Issue(new BuildCommand(1, [builder.Id], "LAB", 15, 15, 0));
        Run(world, 1);
        // The price is paid when the builder puts the site up, not at the order.
        Assert.Equal(0, world.StatisticsOf(1).BuildingsCost);

        var lab = RunUntilSite(world, "LAB", 20 * SimWorld.TicksPerSecond);
        Assert.Equal(800, world.StatisticsOf(1).BuildingsCost);
        Assert.Equal(0, world.StatisticsOf(1).BuildingsBuilt);

        Run(world, 60 * SimWorld.TicksPerSecond);
        Assert.False(lab.UnderConstruction);
        Assert.Equal(1, world.StatisticsOf(1).BuildingsBuilt);
        Assert.Equal(4, world.StatisticsOf(1).Score);

        var money = world.Player(1).Money;
        world.Issue(new SellCommand(1, lab.Id));
        Run(world, 1);
        var refund = world.Player(1).Money - money;
        Assert.True(refund > 0);
        Assert.Equal(800 - refund, world.StatisticsOf(1).BuildingsCost);
        Assert.Equal(0, world.StatisticsOf(1).BuildingsLost); // sold, not lost
    }

    [Fact]
    public void Kills_go_to_the_shooter_by_the_victims_owner_and_losses_to_the_owner()
    {
        var world = World();
        var attacker = world.SpawnUnit("A", 1, FixVec2.CellCenter(10, 10), stats: new UnitStats { MaxHp = 2000, Weapons = [Cannon()] });
        var victim = world.SpawnUnit("B", 2, FixVec2.CellCenter(14, 10), heading: 32768, stats: new UnitStats { MaxHp = 200 });
        var building = world.SpawnStructure("LAB", 2, (14, 14), 0, Lab, Square(14, 14, 2));
        Run(world, 400);
        Assert.Null(world.Find(victim.Id));
        world.Issue(new AttackCommand(1, [attacker.Id], building.Id));
        Run(world, 1200);
        Assert.Null(world.Find(building.Id));

        var shooter = world.StatisticsOf(1);
        Assert.Equal(1, shooter.UnitsDestroyedOf(2));
        Assert.Equal(1, shooter.BuildingsDestroyedOf(2));
        Assert.Equal(1, shooter.UnitsDestroyedTotal);
        Assert.Equal(1, shooter.BuildingsDestroyedTotal);
        Assert.Equal(0, shooter.UnitsLost);
        var owner = world.StatisticsOf(2);
        Assert.Equal(1, owner.UnitsLost);
        Assert.Equal(1, owner.BuildingsLost);
        Assert.Equal(0, owner.UnitsDestroyedTotal);
        // 2 for the unit, 5 for the building; destroyed (2) beyond built (0): 4 × 2 more.
        Assert.Equal(2 + 5 + 8, shooter.Score);
    }

    [Fact]
    public void A_shot_still_in_flight_credits_a_shooter_that_is_gone()
    {
        var world = World();
        var attacker = world.SpawnUnit("A", 1, FixVec2.CellCenter(5, 10), stats: new UnitStats { MaxHp = 100, Weapons = [Cannon(range: 8, speedDivisor: 16)] });
        var victim = world.SpawnUnit("B", 2, FixVec2.CellCenter(12, 10), heading: 32768, stats: new UnitStats { MaxHp = 40 });
        for (var i = 0; i < 400 && !world.Events.OfType<WeaponFired>().Any(f => f.UnitId == attacker.Id); i++)
            world.Step();
        Assert.Contains(world.Events, e => e is WeaponFired f && f.UnitId == attacker.Id);
        world.ScriptKillUnit(attacker.Id);
        Run(world, 2);
        Assert.Null(world.Find(attacker.Id)); // gone before its shot lands
        Assert.NotNull(world.Find(victim.Id));
        Run(world, 200);

        Assert.Null(world.Find(victim.Id));
        Assert.Equal(1, world.StatisticsOf(1).UnitsDestroyedOf(2));
        Assert.Equal(1, world.StatisticsOf(1).UnitsLost); // killed by the script: no one's kill
        Assert.Equal(1, world.StatisticsOf(2).UnitsLost);
    }

    [Fact]
    public void Refined_credits_count_as_harvested()
    {
        var ore = new int[48 * 48];
        for (var y = 8; y <= 12; y++)
        {
            for (var x = 8; x <= 12; x++)
                ore[y * 48 + x] = 100;
        }

        var world = new SimWorld(new NavGrid(48, 48), seed: 3, new ResourceField(48, 48, ore));
        world.SpawnStructure("LCREF", 1, (10, 10), 0, new UnitStats
        {
            MaxHp = 1000, Speed = Fix.Zero, Structure = new StructureStats { Role = StructureRole.MiningRefinery, TicksPerContainer = 40 },
        }, Square(10, 10, 2));
        Run(world, 30 * SimWorld.TicksPerSecond);

        var stats = world.StatisticsOf(1);
        Assert.True(stats.Harvested > 0);
        Assert.Equal(world.Player(1).Money, stats.Harvested);
        Assert.Equal(stats.Harvested, stats.HarvestedMoney); // nothing sent to base
        Assert.Equal(0, stats.MoneySpent);
    }

    [Fact]
    public void Statistics_players_leave_out_neutral_entities_and_players_a_script_disabled()
    {
        var world = World();
        world.SpawnUnit("A", 1, FixVec2.CellCenter(5, 5), stats: Tank);
        world.SpawnUnit("B", 2, FixVec2.CellCenter(30, 30), stats: Tank);
        world.SpawnUnit("C", 3, FixVec2.CellCenter(40, 5), stats: Tank);
        world.SpawnUnit("N", SimWorld.NeutralOwner, FixVec2.CellCenter(20, 40), stats: Tank);
        Run(world, 25);
        Assert.Equal(new[] { 1, 2, 3 }, world.StatisticsPlayers());

        world.Scripting.Player(3).Statistics = false; // EnableStatistics(0)
        Assert.Equal(new[] { 1, 2 }, world.StatisticsPlayers());
    }

    [Fact]
    public void Snapshots_carry_the_statistics_which_stay_out_of_the_state_hash()
    {
        var world = World();
        var factory = world.SpawnStructure("FACTORY", 1, (20, 20), 0, Factory, Square(20, 20));
        world.SpawnUnit("GUNNER", 1, FixVec2.CellCenter(10, 10), stats: Gunner);
        world.SpawnUnit("TARGET", 2, FixVec2.CellCenter(14, 10), heading: 32768, stats: Target);
        world.Issue(new ProduceCommand(1, factory.Id, "TANK"));
        Run(world, 400);
        var before = world.StatisticsOf(1);
        Assert.Equal(1, before.UnitsBuilt);
        Assert.Equal(1, before.UnitsDestroyedOf(2));

        // Through JSON, as the campaign carries a world.
        var json = JsonSerializer.Serialize(world.CaptureSnapshot());
        var snapshot = JsonSerializer.Deserialize<WorldSnapshot>(json)!;
        var restored = World();
        restored.ApplySnapshot(snapshot);
        var after = restored.StatisticsOf(1);
        Assert.Equal(before.UnitsBuilt, after.UnitsBuilt);
        Assert.Equal(before.UnitsCost, after.UnitsCost);
        Assert.Equal(before.UnitsDestroyedOf(2), after.UnitsDestroyedOf(2));
        Assert.Equal(before.Score, after.Score);
        Assert.Equal(world.StatisticsOf(2).UnitsLost, restored.StatisticsOf(2).UnitsLost);
        Assert.Equal(world.StateHash(), restored.StateHash());

        // Other counters, the same world: the same hash.
        var changed = JsonSerializer.Deserialize<WorldSnapshot>(json)!;
        changed.Statistics.Clear();
        var other = World();
        other.ApplySnapshot(changed);
        Assert.Equal(0, other.StatisticsOf(1).UnitsBuilt);
        Assert.Equal(restored.StateHash(), other.StateHash());

        // Both go on alike; the restored one counts on from where the original was.
        world.Issue(new ProduceCommand(1, factory.Id, "TANK"));
        restored.Issue(new ProduceCommand(1, factory.Id, "TANK"));
        Run(world, 300);
        Run(restored, 300);
        Assert.Equal(world.StateHash(), restored.StateHash());
        Assert.Equal(2, restored.StatisticsOf(1).UnitsBuilt);
        Assert.Equal(JsonSerializer.Serialize(world.CaptureSnapshot().Statistics), JsonSerializer.Serialize(restored.CaptureSnapshot().Statistics));
    }

    [Fact]
    public void The_same_game_twice_counts_the_same()
    {
        string Play()
        {
            var world = World();
            var factory = world.SpawnStructure("FACTORY", 1, (20, 20), 0, Factory, Square(20, 20));
            world.SpawnStructure("LAB", 1, (30, 30), 0, Lab, Square(30, 30, 2));
            world.SpawnUnit("A", 1, FixVec2.CellCenter(10, 10), stats: new UnitStats { MaxHp = 600, Weapons = [Cannon()] });
            world.SpawnUnit("B", 2, FixVec2.CellCenter(14, 10), heading: 32768, stats: new UnitStats { MaxHp = 600, Weapons = [Cannon()] });
            world.SpawnUnit("C", 2, FixVec2.CellCenter(14, 12), heading: 32768, stats: new UnitStats { MaxHp = 300, Weapons = [Cannon()] });
            world.Issue(new ProduceCommand(1, factory.Id, "TANK"));
            world.Issue(new ResearchCommand(1, 1));
            Run(world, 600);
            Assert.True(world.StatisticsOf(1).UnitsDestroyedTotal + world.StatisticsOf(2).UnitsDestroyedTotal > 0, "nothing destroyed");
            return JsonSerializer.Serialize(world.CaptureSnapshot().Statistics);
        }

        Assert.Equal(Play(), Play());
    }
}
