using System.Text.Json;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;
using Xunit;

namespace Earth2150.Simulation.Tests;

/// <summary>
/// Combat aircraft rearming over a supply centre's pad (issue #6, stage 2, SimWorld.Rearm; units\Helicopter.eco, Earth2150.exe
/// 0x413240, 0x4A8A40, 0x433760).
/// </summary>
public class RearmTests
{
    private static UnitStats Heli(int magazine = 4, int roundCost = 0) => new()
    {
        MaxHp = 300, Speed = Fix.FromRatio(20, 6), MoveDelay = 6, Movement = MovementClass.Air, TurnRate = 65536, SightRadius = 12,
        Weapons =
        [
            new WeaponStats
            {
                Id = "ROCKETS", Range = Fix.FromInt(5), Damage = 1, ShootDelay = 5, MagazineSize = magazine, NeedsSupply = true, CanTargetAir = true,
                RoundCost = roundCost,
            },
        ],
    };

    private static UnitStats SupplyCentre(int powerNeeded = 0) => new()
    {
        MaxHp = 2400, Speed = Fix.Zero, Structure = new StructureStats { Role = StructureRole.SupplyCenter, PowerNeeded = powerNeeded },
    };

    private static readonly UnitStats Plant = new()
    {
        MaxHp = 2000, Speed = Fix.Zero, Structure = new StructureStats { Role = StructureRole.PowerPlant, PowerProduced = 200, PowerRange = 10, ConnectRange = 10 },
    };

    private static UnitStats Dummy() => new() { MaxHp = 1_000_000, Speed = Fix.Zero };

    private static SimWorld World() => new(new NavGrid(64, 64), seed: 23)
    {
        StatsResolver = type => type switch
        {
            "EDBAB" => SupplyCentre(),
            "EDUA11" => Heli(),
            "EDBPP" => Plant,
            _ => Dummy(),
        },
    };

    private static Unit Centre(SimWorld world, int player, int x, int y, int powerNeeded = 0) =>
        world.SpawnStructure("EDBAB", player, (x, y), 0, SupplyCentre(powerNeeded), [(x, y), (x + 1, y), (x, y + 1), (x + 1, y + 1)]);

    private static Unit SpawnHeli(SimWorld world, int x, int y, UnitStats? stats = null) =>
        world.SpawnUnit("EDUA11", 1, FixVec2.CellCenter(x, y), stats: stats ?? Heli());

    private static void RunUntil(SimWorld world, Func<bool> done, int maxTicks)
    {
        for (var i = 0; i < maxTicks && !done(); i++)
            world.Step();
    }

    [Fact]
    public void A_dry_aircraft_breaks_off_rearms_over_the_pad_and_comes_back_to_its_target()
    {
        var world = World();
        var centre = Centre(world, 1, 8, 8);
        var pad = world.PadCellOf(centre);
        var heli = SpawnHeli(world, 40, 30);
        var target = world.SpawnUnit("TANK", 2, FixVec2.CellCenter(43, 30), stats: Dummy());
        world.Issue(new AttackCommand(1, [heli.Id], target.Id));

        RunUntil(world, () => heli.Order == UnitOrder.Supply, 60 * SimWorld.TicksPerSecond);
        Assert.Equal(UnitOrder.Supply, heli.Order); // a weapon ran dry: it breaks off at once
        var brokeOff = heli.Position.Cell;
        Assert.Equal(0, heli.Weapons[0].Ammo);

        RunUntil(world, () => heli.AirPhase == AirPhase.OnPad, 60 * SimWorld.TicksPerSecond);
        Assert.Equal(pad, heli.Position.Cell);
        Assert.True(heli.AirBand < SimWorld.CruiseBand, $"band {heli.AirBand}"); // down over the pad
        Assert.True(heli.IsAirborne);
        Assert.Equal(0, world.UnitAt(SimWorld.SurfaceLayer, pad.X, pad.Y)); // no ground cell

        var onPadTick = world.Tick;
        RunUntil(world, () => heli.Weapons[0].Ammo > 0, 5 * SimWorld.TicksPerSecond);
        Assert.Equal(4, heli.Weapons[0].Ammo); // every weapon full at once
        Assert.InRange(world.Tick - onPadTick, 19, 22); // after 20 ticks over the pad

        RunUntil(world, () => heli.Order != UnitOrder.Supply, 60 * SimWorld.TicksPerSecond);
        Assert.Equal(brokeOff, heli.Position.Cell); // back where it broke off
        Assert.Equal(UnitOrder.Attack, heli.Order);
        Assert.Equal(target.Id, heli.AttackOrderTargetId);
    }

    [Fact]
    public void While_it_is_rearmed_on_a_working_centre_it_refuses_orders_and_keeps_an_attack_order_for_afterwards()
    {
        var world = World();
        var centre = Centre(world, 1, 8, 8);
        var heli = SpawnHeli(world, 14, 8);
        var target = world.SpawnUnit("TANK", 2, FixVec2.CellCenter(40, 40), stats: Dummy());
        world.ScriptSetAmmo(heli.Id, 0);
        RunUntil(world, () => heli.AirPhase == AirPhase.OnPad, 30 * SimWorld.TicksPerSecond);
        Assert.Equal(AirPhase.OnPad, heli.AirPhase);

        world.Issue(new MoveCommand(1, [heli.Id], 30, 30));
        world.Issue(new StopCommand(1, [heli.Id]));
        world.Issue(new AttackCommand(1, [heli.Id], target.Id));
        world.Step();
        Assert.Equal(UnitOrder.Supply, heli.Order);
        Assert.Equal(AirPhase.OnPad, heli.AirPhase);

        RunUntil(world, () => heli.Order != UnitOrder.Supply, 60 * SimWorld.TicksPerSecond);
        Assert.Equal(UnitOrder.Attack, heli.Order); // the attack it refused is what it goes on with
        Assert.Equal(target.Id, heli.AttackOrderTargetId);
        Assert.NotEqual(world.PadCellOf(centre), heli.Position.Cell);
    }

    [Fact]
    public void A_whole_platoon_order_does_not_pull_a_member_off_a_working_pad()
    {
        var world = World();
        Centre(world, 1, 8, 8);
        var rearmed = SpawnHeli(world, 14, 8);
        var other = SpawnHeli(world, 16, 12);
        world.Issue(new CreatePlatoonCommand(1, [rearmed.Id, other.Id]));
        world.Step();
        Assert.NotEqual(0, rearmed.PlatoonId);
        world.ScriptSetAmmo(rearmed.Id, 0);
        RunUntil(world, () => rearmed.AirPhase == AirPhase.OnPad, 30 * SimWorld.TicksPerSecond);
        Assert.Equal(AirPhase.OnPad, rearmed.AirPhase);

        world.Issue(new MoveCommand(1, [rearmed.Id, other.Id], 40, 40)); // the whole platoon
        world.Step();
        Assert.Equal(UnitOrder.Supply, rearmed.Order); // it is not pulled away without its rounds
        Assert.Equal(AirPhase.OnPad, rearmed.AirPhase);
        Assert.Equal(UnitOrder.Move, other.Order);

        RunUntil(world, () => rearmed.Weapons[0].Ammo > 0, 5 * SimWorld.TicksPerSecond);
        Assert.Equal(4, rearmed.Weapons[0].Ammo);
    }

    [Fact]
    public void A_defensive_platoons_own_attack_leaves_a_member_on_a_working_pad_and_notes_the_target_for_afterwards()
    {
        var world = World();
        Centre(world, 1, 8, 8);
        var rearmed = SpawnHeli(world, 14, 8);
        var other = SpawnHeli(world, 16, 12);
        world.Issue(new CreatePlatoonCommand(1, [rearmed.Id, other.Id]));
        world.Step();
        world.Issue(new SetPlatoonTypeCommand(1, rearmed.PlatoonId, true));
        world.ScriptSetAmmo(rearmed.Id, 0);
        RunUntil(world, () => rearmed.AirPhase == AirPhase.OnPad, 30 * SimWorld.TicksPerSecond);
        Assert.Equal(AirPhase.OnPad, rearmed.AirPhase);

        var intruder = world.SpawnUnit("TANK", 2, FixVec2.CellCenter(12, 8), stats: Dummy()); // 4 cells from the centre
        RunUntil(world, () => other.Order == UnitOrder.Attack, 3 * SimWorld.TicksPerSecond);
        Assert.Equal(UnitOrder.Attack, other.Order); // the platoon sent itself against the threat
        Assert.Equal(UnitOrder.Supply, rearmed.Order); // the one on the pad refused the order
        Assert.Equal(AirPhase.OnPad, rearmed.AirPhase);

        RunUntil(world, () => rearmed.Order != UnitOrder.Supply, 60 * SimWorld.TicksPerSecond);
        Assert.Equal(UnitOrder.Attack, rearmed.Order); // the attack it refused is what it goes on with
        Assert.Equal(intruder.Id, rearmed.AttackOrderTargetId);
    }

    [Fact]
    public void A_switched_off_centre_keeps_it_waiting_over_the_pad()
    {
        var world = World();
        var centre = Centre(world, 1, 8, 8, powerNeeded: 50);
        world.SpawnStructure("EDBPP", 1, (4, 4), 0, Plant, [(4, 4), (5, 4), (4, 5), (5, 5)]);
        var heli = SpawnHeli(world, 14, 8);
        world.Step();
        Assert.True(centre.HasPower);
        world.Issue(new SetPowerCommand(1, centre.Id, false));
        world.ScriptSetAmmo(heli.Id, 0);
        RunUntil(world, () => heli.AirPhase == AirPhase.OnPad, 30 * SimWorld.TicksPerSecond);
        world.Issue(new MoveCommand(1, [heli.Id], 30, 30)); // taken: the centre does not work
        world.Step();
        Assert.Equal(UnitOrder.Move, heli.Order);

        world.ScriptSetAmmo(heli.Id, 0);
        RunUntil(world, () => heli.AirPhase == AirPhase.OnPad, 60 * SimWorld.TicksPerSecond);
        world.Step();
        for (var i = 0; i < 5 * SimWorld.TicksPerSecond; i++)
            world.Step();
        Assert.Equal(0, heli.Weapons[0].Ammo);
        Assert.Equal(AirPhase.OnPad, heli.AirPhase);

        world.Issue(new SetPowerCommand(1, centre.Id, true));
        RunUntil(world, () => heli.Weapons[0].Ammo > 0, 5 * SimWorld.TicksPerSecond);
        Assert.Equal(4, heli.Weapons[0].Ammo);
    }

    [Fact]
    public void Aircraft_take_the_centres_in_reach_in_turn()
    {
        var world = World();
        var near = Centre(world, 1, 20, 8);
        var other = Centre(world, 1, 26, 8); // within 1.5 times the nearest one's distance
        Centre(world, 1, 60, 60); // too far
        var fleet = Enumerable.Range(0, 4).Select(i => SpawnHeli(world, 22 + i, 30)).ToList();
        foreach (var heli in fleet)
            world.ScriptSetAmmo(heli.Id, 0);
        world.Step();
        RunUntil(world, () => fleet.All(h => h.Order == UnitOrder.Supply), SimWorld.TicksPerSecond * 2);
        var centres = fleet.Select(h => h.SupplyTargetId).ToList();
        Assert.Contains(near.Id, centres);
        Assert.Contains(other.Id, centres);
        Assert.Equal(2, centres.Count(id => id == near.Id));
    }

    [Fact]
    public void The_owner_pays_for_the_rounds_and_gets_as_many_as_the_money_allows()
    {
        var world = World();
        world.SetMoney(1, 30);
        Centre(world, 1, 8, 8);
        var heli = SpawnHeli(world, 14, 8, Heli(magazine: 10, roundCost: 10));
        world.ScriptSetAmmo(heli.Id, 0);
        RunUntil(world, () => heli.Weapons[0].Ammo > 0, 30 * SimWorld.TicksPerSecond);
        Assert.Equal(3, heli.Weapons[0].Ammo);
        Assert.Equal(0, world.Player(1).Money);
    }

    [Fact]
    public void A_computer_players_aircraft_rearms_instead_of_fleeing()
    {
        var world = World();
        world.SetComputerPlayer(1);
        Centre(world, 1, 8, 8);
        var heli = SpawnHeli(world, 40, 30);
        var target = world.SpawnUnit("TANK", 2, FixVec2.CellCenter(43, 30), stats: Dummy());
        world.Issue(new AttackCommand(1, [heli.Id], target.Id));
        RunUntil(world, () => heli.Weapons[0].Ammo == 0, 60 * SimWorld.TicksPerSecond);
        world.Step();
        Assert.Equal(UnitOrder.Supply, heli.Order); // Ai\Helicopter: to a supply centre, not the Ai\Tank flight
        RunUntil(world, () => heli.Order != UnitOrder.Supply, 90 * SimWorld.TicksPerSecond);
        Assert.True(heli.Weapons[0].Ammo > 0); // rearmed (it may have fired on the way back, with the target in range)
        Assert.Equal(UnitOrder.Attack, heli.Order);
    }

    [Fact]
    public void Supply_transporters_never_serve_aircraft()
    {
        var world = World();
        world.SpawnUnit("EDUAS1", 1, FixVec2.CellCenter(20, 20), stats: new UnitStats
        {
            MaxHp = 900, Speed = Fix.FromInt(4), Movement = MovementClass.Air, Supply = new SupplyStats { Capacity = 500, PutTicks = 32, LoadTicks = 32 },
        });
        var heli = SpawnHeli(world, 24, 20); // no supply centre: it cannot rearm anywhere
        world.ScriptSetAmmo(heli.Id, 0);
        world.Issue(new RequestSupplyCommand(1, [heli.Id]));
        for (var i = 0; i < 20 * SimWorld.TicksPerSecond; i++)
            world.Step();
        Assert.Equal(0, heli.Weapons[0].Ammo);
        Assert.False(heli.SupplyRequested);
    }

    [Fact]
    public void A_rearming_trip_survives_a_snapshot_tick_for_tick()
    {
        foreach (var at in new[] { 30, 140, 190, 260 })
        {
            SimWorld Make()
            {
                var w = World();
                Centre(w, 1, 8, 8);
                SpawnHeli(w, 30, 20);
                w.SpawnUnit("TANK", 2, FixVec2.CellCenter(33, 20), stats: Dummy());
                return w;
            }

            var a = Make();
            var heli = a.Units.Single(u => u.TypeId == "EDUA11");
            a.Issue(new AttackCommand(1, [heli.Id], a.Units.Single(u => u.TypeId == "TANK").Id));
            for (var i = 0; i < at; i++)
                a.Step();
            var json = JsonSerializer.Serialize(a.CaptureSnapshot());
            var b = Make();
            b.ApplySnapshot(JsonSerializer.Deserialize<WorldSnapshot>(json)!);
            Assert.Equal(a.StateHash(), b.StateHash());
            for (var i = 0; i < 400; i++)
            {
                a.Step();
                b.Step();
                Assert.Equal(a.StateHash(), b.StateHash());
            }
        }
    }
}
