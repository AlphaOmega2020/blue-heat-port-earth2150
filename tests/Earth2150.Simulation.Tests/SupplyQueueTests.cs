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
    public void A_centre_switched_off_while_its_transporter_waits_over_the_pad_does_not_load_or_charge_until_power_returns()
    {
        var world = World();
        var centre = Centre(world, 1, 8, 8, powerNeeded: 50);
        world.SpawnStructure("EDBPP", 1, (4, 4), 0, Plant, [(4, 4), (5, 4), (4, 5), (5, 5)]);
        world.SetMoney(1, 1000);
        var tank = Dry(world, 1, 14, 8, magazine: 2, roundCost: 100);
        var transporter = world.SpawnUnit("EDUAS1", 1, FixVec2.CellCenter(10, 12), stats: Transporter());
        world.Step();
        Assert.True(centre.HasPower);
        RunUntil(world, () => transporter.AirPhase == AirPhase.OnPad && transporter.SupplyPhase == SupplyPhase.Loading, 1500);
        Assert.Equal(SupplyPhase.Loading, transporter.SupplyPhase);
        Assert.Equal(1000, world.Player(1).Money);

        world.Issue(new SetPowerCommand(1, centre.Id, false)); // before the 40 ticks of waiting are up
        Run(world, 600);
        Assert.False(centre.HasPower);
        Assert.Equal(SupplyPhase.Loading, transporter.SupplyPhase); // it keeps waiting
        Assert.Equal(0, transporter.SupplyStock);
        Assert.Equal(0, tank.Weapons[0].Ammo);
        Assert.Equal(1000, world.Player(1).Money); // nothing loaded, nothing paid

        world.Issue(new SetPowerCommand(1, centre.Id, true));
        RunUntil(world, () => tank.Weapons[0].Ammo == 2, 1500);
        Assert.Equal(2, tank.Weapons[0].Ammo);
        Assert.Equal(800, world.Player(1).Money);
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
    public void A_transporter_waits_at_the_centres_rally_point_four_cells_from_the_pad_until_the_player_sets_another()
    {
        var world = World();
        var centre = Centre(world, 1, 20, 20);
        var pad = world.PadCellOf(centre);
        Assert.Equal((pad.X + 4, pad.Y), world.SupplyAssemblyOf(centre)); // 4 cells from the pad along the heading (0)
        var transporter = world.SpawnUnit("EDUAS1", 1, FixVec2.CellCenter(40, 40), stats: Transporter());
        Run(world, 600);
        Assert.Equal(centre.Id, transporter.SupplyCenterId);
        Assert.True(Chebyshev(transporter.Position.Cell, world.SupplyAssemblyOf(centre)) <= 1, $"at {transporter.Position.Cell}");

        world.Issue(new SetRallyPointCommand(2, centre.Id, 50, 50)); // not the owner's: ignored
        Run(world, 1);
        Assert.Equal((pad.X + 4, pad.Y), world.SupplyAssemblyOf(centre));
        world.Issue(new SetRallyPointCommand(1, centre.Id, 10, 40));
        Run(world, 600);
        Assert.Equal((10, 40), world.SupplyAssemblyOf(centre));
        Assert.True(Chebyshev(transporter.Position.Cell, (10, 40)) <= 1, $"at {transporter.Position.Cell}");
    }

    private static int Chebyshev((int X, int Y) a, (int X, int Y) b) => System.Math.Max(System.Math.Abs(a.X - b.X), System.Math.Abs(a.Y - b.Y));

    [Fact]
    public void A_tower_short_of_rounds_is_queued_at_its_centre_when_the_player_asks_for_ammunition()
    {
        var world = World();
        var centre = Centre(world, 1, 4, 4);
        var tower = world.SpawnStructure("TOWER", 1, (12, 8), 0, new UnitStats { MaxHp = 800, Speed = Fix.Zero, Weapons = Tank().Weapons, Structure = new StructureStats() }, [(12, 8)]);
        world.ScriptSetAmmo(tower.Id, 90); // short of rounds, but above the half at which a tower asks by itself
        Run(world, 20);
        Assert.True(SimWorld.NeedsAmmo(tower));
        Assert.Equal(0, centre.SupplyRequestCount);

        world.Issue(new RequestSupplyCommand(1, [tower.Id])); // "Munition anfordern"
        Run(world, 20);
        Assert.Equal(1, centre.SupplyRequestCount);
    }

    [Fact]
    public void A_transporter_handed_to_another_player_gives_the_giver_back_what_it_paid_for_its_load()
    {
        var world = World();
        Centre(world, 1, 4, 4);
        Dry(world, 1, 12, 8, magazine: 2, roundCost: 100);
        Dry(world, 1, 14, 8, magazine: 2, roundCost: 100);
        world.SetMoney(1, 1000);
        world.SetMoney(2, 0);
        var transporter = world.SpawnUnit("EDUAS1", 1, FixVec2.CellCenter(6, 8), stats: Transporter());
        for (var i = 0; i < 600 && transporter.SupplyStock < 4; i++)
            world.Step();
        Assert.Equal(4, transporter.SupplyStock);
        Assert.Equal(600, world.Player(1).Money);

        var given = world.ScriptTransferUnit(transporter.Id, 2)!;
        Assert.Equal(1000, world.Player(1).Money); // the 400 paid for the rounds on board come back
        Assert.Equal(0, world.Player(2).Money);
        Assert.Equal(0, given.SupplyStock);
    }

    [Fact]
    public void A_captured_transporter_gives_its_old_owner_back_what_it_paid_for_its_load()
    {
        var world = World();
        Centre(world, 1, 4, 4);
        Dry(world, 1, 12, 8, magazine: 2, roundCost: 100);
        Dry(world, 1, 14, 8, magazine: 2, roundCost: 100);
        world.SetMoney(1, 1000);
        world.SetMoney(2, 0);
        var transporter = world.SpawnUnit("EDUAS1", 1, FixVec2.CellCenter(6, 8), stats: Transporter());
        for (var i = 0; i < 600 && transporter.SupplyStock < 4; i++)
            world.Step();
        Assert.Equal(4, transporter.SupplyStock);

        world.Capture(transporter, 2);
        Assert.Equal(1000, world.Player(1).Money);
        Assert.Equal(0, world.Player(2).Money);
        Assert.Equal(0, transporter.SupplyStock);
        Assert.Equal(AirPhase.Flying, transporter.AirPhase);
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

    /// <summary>Two weapons, one of them an expensive shell (500 a round) and one free rockets, in the given mount order.</summary>
    private static UnitStats ShellsAndRockets(bool shellsFirst)
    {
        var shells = new WeaponStats { Id = "SHELLS", Range = Fix.FromInt(6), Damage = 1, ShootDelay = 5, MagazineSize = 10, NeedsSupply = true, RoundCost = 500 };
        var rockets = new WeaponStats { Id = "ROCKETS", Range = Fix.FromInt(6), Damage = 1, ShootDelay = 5, MagazineSize = 10, NeedsSupply = true, RoundCost = 0 };
        return new UnitStats { MaxHp = 900, Speed = Fix.Zero, Weapons = shellsFirst ? [shells, rockets] : [rockets, shells] };
    }

    // A weapon's rounds have no public setter: a unit that fired some of them after the loading is stood in for here.
    private static void SetRounds(Unit unit, int weapon, int rounds) =>
        typeof(WeaponState).GetProperty(nameof(WeaponState.Ammo))!.SetValue(unit.Weapons[weapon], rounds);

    [Fact]
    public void Rounds_fired_after_the_loading_are_not_handed_over_unpaid_when_the_shells_come_first()
    {
        // Loaded for 10 free rockets; before the hand-over the unit fires 2 shells. The shells were not paid for: they are not delivered.
        var world = World();
        Centre(world, 1, 4, 4);
        world.SetMoney(1, 10000);
        var unit = world.SpawnUnit("TANK", 1, FixVec2.CellCenter(12, 8), stats: ShellsAndRockets(shellsFirst: true));
        SetRounds(unit, 1, 0);
        var transporter = world.SpawnUnit("EDUAS1", 1, FixVec2.CellCenter(6, 8), stats: Transporter());
        for (var i = 0; i < 900 && transporter.SupplyStock < 10; i++)
            world.Step();
        Assert.Equal(10, transporter.SupplyStock);
        Assert.Equal(10000, world.Player(1).Money); // the rockets are free
        SetRounds(unit, 0, 8);

        for (var i = 0; i < 900 && unit.Weapons[1].Ammo < 10; i++)
            world.Step();
        Assert.Equal(10, unit.Weapons[1].Ammo);
        Assert.Equal(8, unit.Weapons[0].Ammo); // not handed over for nothing
        Assert.Equal(10000, world.Player(1).Money);

        world.Issue(new RequestSupplyCommand(1, [unit.Id])); // "Munition anfordern" for the 2 shells it lacks, paid for now
        Run(world, 1500);
        Assert.Equal(10, unit.Weapons[0].Ammo);
        Assert.Equal(9000, world.Player(1).Money);
    }

    [Fact]
    public void Rounds_paid_for_and_not_handed_over_are_refunded_when_the_rockets_come_first()
    {
        // Loaded for 10 shells (5000); before the hand-over the unit fires 2 rockets, which come first in mount order and are free.
        var world = World();
        Centre(world, 1, 4, 4);
        world.SetMoney(1, 10000);
        var unit = world.SpawnUnit("TANK", 1, FixVec2.CellCenter(12, 8), stats: ShellsAndRockets(shellsFirst: false));
        SetRounds(unit, 0, 10);
        SetRounds(unit, 1, 0);
        var transporter = world.SpawnUnit("EDUAS1", 1, FixVec2.CellCenter(6, 8), stats: Transporter());
        for (var i = 0; i < 900 && transporter.SupplyStock < 10; i++)
            world.Step();
        Assert.Equal(10, transporter.SupplyStock);
        Assert.Equal(5000, world.Player(1).Money);
        SetRounds(unit, 0, 8);

        for (var i = 0; i < 900 && unit.Weapons[1].Ammo == 0; i++)
            world.Step();
        Assert.Equal(10, unit.Weapons[0].Ammo); // the 2 free rockets it fired come back first
        Assert.Equal(8, unit.Weapons[1].Ammo); // of the 10 shells paid for, the 8 that fit the rest of the rounds
        Assert.Equal(5000, world.Player(1).Money);

        world.Issue(new RequestSupplyCommand(1, [unit.Id])); // the 2 shells it still lacks
        Run(world, 1500); // the 2 shells not handed over are refunded at the next loading, which pays for the 2 it asks for
        Assert.Equal(10, unit.Weapons[1].Ammo);
        Assert.Equal(5000 + 1000 - 1000, world.Player(1).Money);
    }

    private static void RunUntil(SimWorld world, Func<bool> done, int maxTicks)
    {
        for (var i = 0; i < maxTicks && !done(); i++)
            world.Step();
    }

    [Fact]
    public void A_transporter_whose_centre_is_destroyed_over_its_pad_loads_only_over_the_next_centres_pad()
    {
        var world = World();
        var first = Centre(world, 1, 4, 4);
        var second = Centre(world, 1, 40, 40);
        var tank = Dry(world, 1, 12, 8);
        var transporter = world.SpawnUnit("EDUAS1", 1, FixVec2.CellCenter(6, 8), stats: Transporter());
        RunUntil(world, () => transporter.AirPhase == AirPhase.OnPad && transporter.SupplyPhase == SupplyPhase.Loading, 900);
        Assert.Equal(world.PadCellOf(first), transporter.Position.Cell);

        // The centre is looked up again on the scan ticks (one in ten): kill it so that the very next step is one. Otherwise the trip
        // would end at once (no centre) and a new one would start, which also loads at the new pad without the reassignment.
        while (world.Tick % 10 != 0)
            world.Step();
        Assert.Equal(SupplyPhase.Loading, transporter.SupplyPhase);
        Assert.Equal(AirPhase.OnPad, transporter.AirPhase);
        world.ScriptKillUnit(first.Id);
        world.Step();
        Assert.Equal(second.Id, transporter.SupplyCenterId);
        Assert.Equal(UnitOrder.Supply, transporter.Order); // the same trip goes on
        Assert.Equal(SupplyPhase.ToCenter, transporter.SupplyPhase); // on its way to the new pad, not loading over the old one
        Assert.Equal(AirPhase.Flying, transporter.AirPhase);
        var padOfSecond = world.PadCellOf(second);
        (int X, int Y)? loadedAt = null;
        for (var i = 0; i < 3000 && tank.Weapons[0].Ammo == 0; i++)
        {
            world.Step();
            if (loadedAt == null && transporter.SupplyStock > 0)
                loadedAt = transporter.Position.Cell;
        }

        Assert.Equal(second.Id, transporter.SupplyCenterId);
        Assert.Equal(padOfSecond, loadedAt); // it flew to the new pad first; the old one is gone
        Assert.Equal(10, tank.Weapons[0].Ammo);
    }

    [Fact]
    public void A_transporter_drops_a_delivery_whose_unit_went_underground_on_the_way_and_the_cost_comes_back_at_the_next_loading()
    {
        var world = World();
        Centre(world, 1, 4, 4);
        world.SetMoney(1, 1000);
        var gone = Dry(world, 1, 40, 8, magazine: 2, roundCost: 100, moves: false);
        var transporter = world.SpawnUnit("EDUAS1", 1, FixVec2.CellCenter(6, 8), stats: Transporter());
        RunUntil(world, () => transporter.Order == UnitOrder.Supply && transporter.SupplyPhase == SupplyPhase.ToTarget, 1500);
        Assert.Equal(SupplyPhase.ToTarget, transporter.SupplyPhase);
        Assert.Equal(gone.Id, transporter.SupplyTargetId);
        Assert.Equal(800, world.Player(1).Money); // paid at the loading

        // An aircraft's planner ignores layers: the unit went down a tunnel, it would chase its surface cell for good. The layer has no
        // public setter, a unit that drove through an entrance is stood in for here.
        typeof(Unit).GetProperty(nameof(Unit.Layer))!.SetValue(gone, SimWorld.UndergroundLayer);
        world.Step();
        Assert.Equal(UnitOrder.Idle, transporter.Order); // the trip ended instead of chasing an unreachable unit
        Assert.Equal(SupplyPhase.Idle, transporter.SupplyPhase);
        Run(world, 20);
        Assert.Equal(0, gone.Weapons[0].Ammo);
        Assert.Equal(0, transporter.SupplyStock); // the delivery is dropped
        Assert.Equal(800, world.Player(1).Money); // the refund waits for the next loading

        var next = Dry(world, 1, 12, 8, percent: 50, magazine: 2, roundCost: 100); // 1 round short: 100
        RunUntil(world, () => next.Weapons[0].Ammo == 2, 2000);
        Assert.Equal(2, next.Weapons[0].Ammo);
        Assert.Equal(900, world.Player(1).Money); // 800 + the 200 refunded - the 100 paid now
    }

    [Fact]
    public void A_transporter_hands_no_rounds_to_an_allys_unit_that_was_given_away_after_loading_and_the_cost_comes_back_at_the_next_loading()
    {
        var world = World();
        world.Scripting.SetRelation(1, 2, Scripting.Relation.Ally);
        world.Scripting.SetRelation(2, 1, Scripting.Relation.Ally);
        Centre(world, 1, 4, 4);
        world.SetMoney(1, 1000);
        world.SetMoney(2, 0);
        var given = Dry(world, 1, 40, 8, magazine: 2, roundCost: 100, moves: false);
        var transporter = world.SpawnUnit("EDUAS1", 1, FixVec2.CellCenter(6, 8), stats: Transporter());
        RunUntil(world, () => transporter.Order == UnitOrder.Supply && transporter.SupplyPhase == SupplyPhase.ToTarget, 1500);
        Assert.Equal(SupplyPhase.ToTarget, transporter.SupplyPhase);
        Assert.Equal(800, world.Player(1).Money); // paid at the loading

        world.Capture(given, 2); // changes hands within the alliance: the rounds the giver paid for are not for the ally's unit
        Run(world, 600);
        Assert.Equal(0, given.Weapons[0].Ammo);
        Assert.Equal(0, transporter.SupplyStock);
        Assert.Equal(800, world.Player(1).Money); // the refund waits for the next loading
        Assert.Equal(0, world.Player(2).Money);

        var next = Dry(world, 1, 12, 8, percent: 50, magazine: 2, roundCost: 100); // 1 round short: 100
        RunUntil(world, () => next.Weapons[0].Ammo == 2, 2000);
        Assert.Equal(2, next.Weapons[0].Ammo);
        Assert.Equal(900, world.Player(1).Money); // 800 + the 200 refunded - the 100 paid now
    }

    [Fact]
    public void A_transporter_that_ends_its_trip_without_a_centre_leaves_the_pad_phase_and_settles_at_the_cruising_band()
    {
        var world = World();
        var centre = Centre(world, 1, 4, 4);
        Dry(world, 1, 12, 8);
        var transporter = world.SpawnUnit("EDUAS1", 1, FixVec2.CellCenter(6, 8), stats: Transporter());
        RunUntil(world, () => transporter.AirPhase == AirPhase.OnPad && transporter.SupplyPhase == SupplyPhase.Loading, 900);
        Assert.Equal(AirPhase.OnPad, transporter.AirPhase);

        world.ScriptKillUnit(centre.Id); // no centre left: the trip ends and nothing plans a way
        Run(world, 10 * SimWorld.TicksPerSecond);
        Assert.Equal(UnitOrder.Idle, transporter.Order);
        Assert.Equal(AirPhase.Flying, transporter.AirPhase);
        Assert.Equal(SimWorld.CruiseBand, transporter.AirBand);
    }

    [Fact]
    public void A_unit_that_changed_hands_asks_its_new_owner_while_the_old_centre_is_switched_off()
    {
        var world = World();
        var old = Centre(world, 1, 8, 8, powerNeeded: 50); // never powered: it does not look at its queue
        var mine = Centre(world, 2, 50, 50);
        var tank = Dry(world, 1, 12, 8);
        Run(world, 10);
        Assert.Equal(1, old.SupplyRequestCount);

        world.Capture(tank, 2);
        Run(world, 10);
        Assert.Equal(1, mine.SupplyRequestCount); // the old owner's stale request does not hold it back
    }

    [Fact]
    public void A_centre_does_not_load_or_pay_for_a_unit_that_changed_hands_after_it_asked()
    {
        var world = World();
        Centre(world, 1, 4, 4);
        var tank = Dry(world, 1, 12, 8, magazine: 2, roundCost: 100);
        world.SetMoney(1, 1000);
        var transporter = world.SpawnUnit("EDUAS1", 1, FixVec2.CellCenter(6, 8), stats: Transporter());
        RunUntil(world, () => transporter.Order == UnitOrder.Supply && transporter.SupplyPhase == SupplyPhase.ToCenter, 900);
        Assert.Equal(SupplyPhase.ToCenter, transporter.SupplyPhase);

        world.Capture(tank, 2); // within the call-to-load window: the centre does not look at its queue meanwhile
        for (var i = 0; i < 900; i++)
        {
            world.Step();
            Assert.Equal(1000, world.Player(1).Money);
        }

        Assert.Equal(0, transporter.SupplyStock);
    }

    [Fact]
    public void A_centre_does_not_load_or_pay_for_a_unit_that_changed_layer_after_it_asked()
    {
        var world = World();
        Centre(world, 1, 4, 4);
        var tank = Dry(world, 1, 12, 8, magazine: 2, roundCost: 100);
        world.SetMoney(1, 1000);
        var transporter = world.SpawnUnit("EDUAS1", 1, FixVec2.CellCenter(6, 8), stats: Transporter());
        RunUntil(world, () => transporter.Order == UnitOrder.Supply && transporter.SupplyPhase == SupplyPhase.ToCenter, 900);
        Assert.Equal(SupplyPhase.ToCenter, transporter.SupplyPhase);

        // The layer has no public setter: a unit that drove through a tunnel entrance is stood in for (as above).
        typeof(Unit).GetProperty(nameof(Unit.Layer))!.SetValue(tank, SimWorld.UndergroundLayer);
        for (var i = 0; i < 900; i++)
        {
            world.Step();
            Assert.Equal(1000, world.Player(1).Money);
        }

        Assert.Equal(0, transporter.SupplyStock);
        Assert.Equal(0, tank.Weapons[0].Ammo);
    }

    [Fact]
    public void A_captured_supply_centre_keeps_no_request_of_the_old_owner()
    {
        var world = World();
        var centre = Centre(world, 1, 8, 8, powerNeeded: 50);
        Dry(world, 1, 12, 8);
        Run(world, 10);
        Assert.Equal(1, centre.SupplyRequestCount);

        world.Capture(centre, 2);
        Assert.Equal(0, centre.SupplyRequestCount);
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
