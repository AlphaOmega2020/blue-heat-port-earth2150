using System.Text.Json;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;
using Xunit;

namespace Earth2150.Simulation.Tests;

/// <summary>Supply centres' request queues, their transporters' loading trips and the "Reaktion" setting (SimWorld.SupplyQueue, issue #6).</summary>
public class SupplyQueueTests
{
    private static UnitStats Tank(int magazine = 10, int roundCost = 0, bool moves = true) => new()
    {
        MaxHp = 900, Speed = moves ? Fix.FromInt(2) : Fix.Zero,
        Weapons =
        [
            new WeaponStats
            {
                Id = "CANNON", Range = Fix.FromInt(6), Damage = 1, ShootDelay = 5, MagazineSize = magazine, ReloadDelay = 600, NeedsSupply = true,
                RoundCost = roundCost,
            },
        ],
    };

    private static UnitStats Transporter() => new()
    {
        MaxHp = 900, Speed = Fix.FromInt(4), Movement = MovementClass.Air, Supply = new SupplyStats { Capacity = 500, PutTicks = 32, LoadTicks = 32 },
    };

    private static UnitStats SupplyCentre(int powerNeeded = 0) => new()
    {
        MaxHp = 2400, Speed = Fix.Zero, Structure = new StructureStats { Role = StructureRole.SupplyCenter, PowerNeeded = powerNeeded },
    };

    private static readonly UnitStats Plant = new()
    {
        MaxHp = 2000, Speed = Fix.Zero, Structure = new StructureStats { Role = StructureRole.PowerPlant, PowerProduced = 200, PowerRange = 10, ConnectRange = 10 },
    };

    // Restored entities get their stats by type (the snapshot test's tanks).
    private static SimWorld World() => new(new NavGrid(64, 64), seed: 21)
    {
        StatsResolver = type => type switch
        {
            "EDBAB" => SupplyCentre(),
            "EDUAS1" => Transporter(),
            "EDBPP" => Plant,
            _ => Tank(roundCost: 10),
        },
    };

    private static void Run(SimWorld world, int ticks)
    {
        for (var i = 0; i < ticks; i++)
            world.Step();
    }

    private static Unit Centre(SimWorld world, int player, int x, int y, int powerNeeded = 0) =>
        world.SpawnStructure("EDBAB", player, (x, y), 0, SupplyCentre(powerNeeded), [(x, y), (x + 1, y), (x, y + 1), (x + 1, y + 1)]);

    private static Unit Dry(SimWorld world, int player, int x, int y, int percent = 0, int magazine = 10, int roundCost = 0, bool moves = true)
    {
        var unit = world.SpawnUnit("TANK", player, FixVec2.CellCenter(x, y), stats: Tank(magazine, roundCost, moves));
        world.ScriptSetAmmo(unit.Id, percent);
        return unit;
    }

    [Fact]
    public void The_players_units_ask_at_half_their_rounds_the_computers_only_when_a_weapon_ran_dry()
    {
        var world = World();
        world.SetComputerPlayer(2);
        var mine = Centre(world, 1, 4, 4);
        var theirs = Centre(world, 2, 50, 50);
        Dry(world, 1, 10, 10, percent: 50);
        var half = Dry(world, 2, 54, 54, percent: 50, moves: false);
        Run(world, 10);
        Assert.Equal(1, mine.SupplyRequestCount); // units\Tank.eco: SendSupplyRequest in OnCannonLowAmmo
        Assert.Equal(0, theirs.SupplyRequestCount); // units\Ai\Tank.eco never asks

        world.ScriptSetAmmo(half.Id, 0);
        Run(world, 10);
        Assert.Equal(1, theirs.SupplyRequestCount); // the engine asks for a dry weapon (0x4B5870)
        Run(world, 10);
        Assert.Equal(1, theirs.SupplyRequestCount); // a unit asks once
    }

    [Fact]
    public void A_request_waits_by_its_kind_the_distance_and_the_centres_reaction()
    {
        var world = World();
        var centre = Centre(world, 1, 4, 4);
        var (cx, cy) = centre.Position.Cell;
        var near = Dry(world, 1, cx + 5, cy, percent: 100);
        var far = Dry(world, 1, cx + 40, cy, percent: 100);
        int Delay(Unit unit, bool engine) => world.SupplyDelay(centre, new SupplyRequest(unit.Id, engine, 0));

        Assert.Equal(40, Delay(near, false)); // a script's request
        Assert.Equal(100 + 80 * 30 / 246, Delay(far, false));
        Assert.Equal(SupplyReaction.Quick, centre.SupplyReaction); // the constructor's default
        Assert.Equal(80, Delay(near, true));
        Assert.Equal(140 + 80 * 30 / 246, Delay(far, true));

        world.Issue(new SetSupplyReactionCommand(2, centre.Id, SupplyReaction.Slow)); // not the owner's: ignored
        Run(world, 1);
        Assert.Equal(SupplyReaction.Quick, centre.SupplyReaction);
        world.Issue(new SetSupplyReactionCommand(1, centre.Id, SupplyReaction.Average));
        Run(world, 1);
        Assert.Equal(250, Delay(near, true));
        Assert.Equal(350 + 200 * 30 / 246, Delay(far, true));
        Assert.Equal(40, Delay(near, false)); // the setting is for the engine's requests only
        world.Issue(new SetSupplyReactionCommand(1, centre.Id, SupplyReaction.Slow));
        Run(world, 1);
        Assert.Equal(350, Delay(near, true));
        Assert.Equal(450 + 300 * 30 / 246, Delay(far, true));
    }

    [Fact]
    public void A_slow_centre_lets_a_dry_unit_wait_unless_the_queue_fills_a_transporter()
    {
        var world = World();
        world.SetComputerPlayer(1);
        var centre = Centre(world, 1, 4, 4);
        world.Issue(new SetSupplyReactionCommand(1, centre.Id, SupplyReaction.Slow));
        var tank = Dry(world, 1, 12, 8, moves: false);
        world.SpawnUnit("EDUAS1", 1, FixVec2.CellCenter(6, 8), stats: Transporter());
        Run(world, 300);
        Assert.Equal(1, centre.SupplyRequestCount); // 350 ticks for the engine's request at a slow centre
        Assert.Equal(0, tank.Weapons[0].Ammo);
        Run(world, 500);
        Assert.Equal(0, centre.SupplyRequestCount);
        Assert.Equal(10, tank.Weapons[0].Ammo);

        // Requests that fill a transporter call it in at the next look, whatever the setting.
        var full = World();
        full.SetComputerPlayer(1);
        var depot = Centre(full, 1, 4, 4);
        full.Issue(new SetSupplyReactionCommand(1, depot.Id, SupplyReaction.Slow));
        var big = Dry(full, 1, 12, 8, magazine: 300, moves: false);
        Dry(full, 1, 14, 8, magazine: 300, moves: false);
        full.SpawnUnit("EDUAS1", 1, FixVec2.CellCenter(6, 8), stats: Transporter());
        Run(full, 300);
        Assert.Equal(300, big.Weapons[0].Ammo);
        Assert.Equal(1, depot.SupplyRequestCount); // the second did not fit; it waits out its delay
    }

    [Fact]
    public void A_switched_off_centre_neither_calls_its_transporter_nor_loads_it()
    {
        var world = World();
        var centre = Centre(world, 1, 8, 8, powerNeeded: 50);
        world.SpawnStructure("EDBPP", 1, (4, 4), 0, Plant, [(4, 4), (5, 4), (4, 5), (5, 5)]);
        var tank = Dry(world, 1, 14, 8);
        world.SpawnUnit("EDUAS1", 1, FixVec2.CellCenter(10, 12), stats: Transporter());
        world.Step();
        Assert.True(centre.HasPower);
        world.Issue(new SetPowerCommand(1, centre.Id, false));
        Run(world, 600);
        Assert.Equal(1, centre.SupplyRequestCount);
        Assert.Equal(0, tank.Weapons[0].Ammo);

        world.Issue(new SetPowerCommand(1, centre.Id, true));
        Run(world, 600);
        Assert.Equal(10, tank.Weapons[0].Ammo);
    }

    [Fact]
    public void A_centre_without_transporters_hands_its_queue_to_one_that_has()
    {
        var world = World();
        var near = Centre(world, 1, 4, 4);
        var other = Centre(world, 1, 40, 40);
        var tank = Dry(world, 1, 8, 8);
        Run(world, 10);
        Assert.Equal(1, near.SupplyRequestCount); // nobody has transporters: the nearest centre takes it

        var transporter = world.SpawnUnit("EDUAS1", 1, FixVec2.CellCenter(42, 38), stats: Transporter());
        world.Issue(new SupplyCommand(1, [transporter.Id], other.Id));
        Run(world, 900);
        Assert.Equal(other.Id, transporter.SupplyCenterId);
        Assert.Equal(0, near.SupplyRequestCount);
        Assert.Equal(10, tank.Weapons[0].Ammo);
    }

    [Fact]
    public void A_transporter_serves_its_own_players_centre_not_a_nearer_allied_one()
    {
        var world = World();
        world.Scripting.SetRelation(1, 2, Scripting.Relation.Ally);
        world.Scripting.SetRelation(2, 1, Scripting.Relation.Ally);
        var allied = Centre(world, 2, 4, 4);
        var own = Centre(world, 1, 40, 40);
        var foreign = Dry(world, 2, 8, 8, roundCost: 10);
        world.SetMoney(1, 1000);
        world.SetMoney(2, 1000);
        var transporter = world.SpawnUnit("EDUAS1", 1, FixVec2.CellCenter(6, 8), stats: Transporter());
        Run(world, 900);
        Assert.Equal(own.Id, transporter.SupplyCenterId); // the allied centre is nearer, but it is not its centre
        Assert.NotEqual(allied.Id, transporter.SupplyCenterId);
        Assert.Equal(0, foreign.Weapons[0].Ammo); // the ally's request is not served by a foreign transporter
        Assert.Equal(1000, world.Player(1).Money);
        Assert.Equal(1000, world.Player(2).Money);
    }

    [Fact]
    public void A_landed_transporter_stays_down_away_from_its_rally_point_until_called_in()
    {
        var world = World();
        var centre = Centre(world, 1, 4, 4);
        var transporter = world.SpawnUnit("EDUAS1", 1, FixVec2.CellCenter(30, 30), stats: Transporter());
        Run(world, 1);
        world.Issue(new LandCommand(1, [transporter.Id]));
        Run(world, 200);
        Assert.True(transporter.IsGrounded, $"phase {transporter.AirPhase}"); // no delivery, no way back to the rally point
        Assert.Equal((30, 30), transporter.Position.Cell);

        var tank = Dry(world, 1, 12, 8);
        Run(world, 900);
        Assert.Equal(10, tank.Weapons[0].Ammo); // its centre's call-in lifts it off
        Assert.Equal(centre.Id, transporter.SupplyCenterId);
    }

    [Fact]
    public void What_was_paid_for_and_not_handed_over_is_refunded_at_the_next_loading()
    {
        var world = World();
        Centre(world, 1, 4, 4);
        var kept = Dry(world, 1, 12, 8, magazine: 2, roundCost: 100);
        var lost = Dry(world, 1, 14, 8, magazine: 2, roundCost: 100);
        world.SetMoney(1, 1000);
        var transporter = world.SpawnUnit("EDUAS1", 1, FixVec2.CellCenter(6, 8), stats: Transporter());
        for (var i = 0; i < 600 && transporter.SupplyStock < 4; i++)
            world.Step();
        Assert.Equal(4, transporter.SupplyStock);
        Assert.Equal(600, world.Player(1).Money); // both paid for at the loading

        world.ScriptKillUnit(lost.Id);
        Run(world, 600);
        Assert.Equal(2, kept.Weapons[0].Ammo);
        Assert.Equal(600, world.Player(1).Money); // the refund waits for the next loading

        world.ScriptSetAmmo(kept.Id, 50);
        Run(world, 600);
        Assert.Equal(2, kept.Weapons[0].Ammo);
        Assert.Equal(600 + 200 - 100, world.Player(1).Money);
    }

    [Fact]
    public void Queues_and_loads_survive_a_snapshot_tick_for_tick()
    {
        SimWorld Make()
        {
            var w = World();
            var centre = Centre(w, 1, 4, 4);
            w.Issue(new SetSupplyReactionCommand(1, centre.Id, SupplyReaction.Average));
            Dry(w, 1, 12, 8, roundCost: 10);
            Dry(w, 1, 40, 40, roundCost: 10);
            Dry(w, 1, 20, 50, percent: 50, roundCost: 10);
            w.SetMoney(1, 1000);
            w.SpawnUnit("EDUAS1", 1, FixVec2.CellCenter(6, 8), stats: Transporter());
            return w;
        }

        var a = Make();
        Run(a, 150);
        var json = JsonSerializer.Serialize(a.CaptureSnapshot());
        var b = Make();
        b.ApplySnapshot(JsonSerializer.Deserialize<WorldSnapshot>(json)!);
        Assert.Equal(a.StateHash(), b.StateHash());
        for (var i = 0; i < 900; i++)
        {
            a.Step();
            b.Step();
            Assert.Equal(a.StateHash(), b.StateHash());
        }
    }
}
