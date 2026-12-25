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
    private static UnitStats Heli(int magazine = 4, int roundCost = 0, bool antiAir = true) => new()
    {
        MaxHp = 300, Speed = Fix.FromRatio(20, 6), MoveDelay = 6, Movement = MovementClass.Air, TurnRate = 65536, SightRadius = 12,
        Weapons =
        [
            new WeaponStats
            {
                Id = "ROCKETS", Range = Fix.FromInt(5), Damage = 1, ShootDelay = 5, MagazineSize = magazine, NeedsSupply = true, CanTargetAir = antiAir,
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
        Assert.Equal(384 + 64 * heli.AirBand, heli.AirHeight); // at the height of that band: flat ground without heights is 384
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
    public void An_aircraft_with_less_than_a_salvo_left_rearms_although_it_has_rounds()
    {
        // Two rounds per salvo, one round left (an old save, no ran-dry mark): the original fires whole salvos only and counts such a
        // weapon as out of ammunition (0x450BD1), so the aircraft rearms.
        var salvo = new UnitStats
        {
            MaxHp = 300, Speed = Fix.FromRatio(20, 6), MoveDelay = 6, Movement = MovementClass.Air, TurnRate = 65536, SightRadius = 12,
            Weapons = [new WeaponStats { Id = "ROCKETS", Range = Fix.FromInt(5), Damage = 1, ShootDelay = 5, MagazineSize = 4, Projectiles = 2, NeedsSupply = true }],
        };
        var source = World();
        Centre(source, 1, 8, 8);
        var seed = SpawnHeli(source, 40, 30, salvo);
        var snapshot = source.CaptureSnapshot();
        snapshot.Entities.Single(e => e.Id == seed.Id).Ammo = [1];

        var world = World();
        var others = world.StatsResolver!;
        world.StatsResolver = type => type == "EDUA11" ? salvo : others(type);
        world.ApplySnapshot(snapshot);
        var heli = world.Units.Single(u => u.TypeId == "EDUA11");
        Assert.Equal(1, heli.Weapons[0].Ammo);
        Assert.True(SimWorld.LacksSalvo(heli.Weapons[0]));

        RunUntil(world, () => heli.Weapons[0].Ammo == 4, 120 * SimWorld.TicksPerSecond);
        Assert.Equal(4, heli.Weapons[0].Ammo); // it flew to the pad and was filled
    }

    [Fact]
    public void A_second_rearm_order_on_the_way_keeps_the_attack_it_goes_back_to()
    {
        var world = World();
        Centre(world, 1, 8, 8);
        var heli = SpawnHeli(world, 40, 30);
        var target = world.SpawnUnit("TANK", 2, FixVec2.CellCenter(43, 30), stats: Dummy());
        world.Issue(new AttackCommand(1, [heli.Id], target.Id));
        RunUntil(world, () => heli.Order == UnitOrder.Supply, 60 * SimWorld.TicksPerSecond);
        Assert.Equal(UnitOrder.Supply, heli.Order);

        world.Issue(new FetchSupplyCommand(1, [heli.Id])); // F6 on the way: the trip starts again, the way back stays
        world.Step();
        Assert.Equal(UnitOrder.Supply, heli.Order);

        RunUntil(world, () => heli.Order != UnitOrder.Supply, 90 * SimWorld.TicksPerSecond);
        Assert.Equal(UnitOrder.Attack, heli.Order);
        Assert.Equal(target.Id, heli.AttackOrderTargetId);
    }

    /// <summary>
    /// A two-cell supply centre at its anchor and the cell east of it, whose second cell (the pad, one cell ahead of the anchor) takes
    /// <paramref name="clearance"/> bands from the ground up: the aircraft hovers at the lowest band above that top.
    /// </summary>
    private static UnitStats TallCentre(int clearance) => new()
    {
        MaxHp = 2400, Speed = Fix.Zero,
        Structure = new StructureStats
        {
            Role = StructureRole.SupplyCenter,
            Footprint = new FootprintShape([[(0, 0), (0, -1)], [(0, 0), (1, 0)], [(0, 0), (0, 1)], [(0, 0), (-1, 0)]],
                [[0, 0], [0, 0], [0, 0], [0, 0]],
                [[0, (byte)clearance], [0, (byte)clearance], [0, (byte)clearance], [0, (byte)clearance]]),
        },
    };

    [Fact]
    public void A_pad_under_a_tall_building_top_is_reached_at_the_lowest_band_above_it_and_the_aircraft_is_rearmed()
    {
        var world = World();
        var centre = world.SpawnStructure("EDBAB", 1, (8, 8), 0, TallCentre(2));
        var pad = world.PadCellOf(centre);
        var heli = SpawnHeli(world, 14, 8);
        world.Step(); // the building's clearance is stamped with the tick
        Assert.Equal(2, world.ClearanceAt(pad.X, pad.Y));
        world.ScriptSetAmmo(heli.Id, 0);

        RunUntil(world, () => heli.AirPhase == AirPhase.OnPad, 30 * SimWorld.TicksPerSecond);
        Assert.Equal(AirPhase.OnPad, heli.AirPhase); // it does not bob between the band above the top and the one the next tick lifts it out of
        Assert.Equal(pad, heli.Position.Cell);
        Assert.Equal(3, heli.AirBand); // the lowest band whose lower neighbour is above the top

        RunUntil(world, () => heli.Weapons[0].Ammo > 0, 5 * SimWorld.TicksPerSecond);
        Assert.Equal(4, heli.Weapons[0].Ammo);
        RunUntil(world, () => heli.Order != UnitOrder.Supply, 60 * SimWorld.TicksPerSecond);
        Assert.NotEqual(UnitOrder.Supply, heli.Order);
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
    public void An_aircraft_handed_to_another_player_over_the_pad_flies_on_instead_of_staying_down()
    {
        var world = World();
        Centre(world, 1, 8, 8);
        var heli = SpawnHeli(world, 14, 8);
        world.ScriptSetAmmo(heli.Id, 0);
        RunUntil(world, () => heli.AirPhase == AirPhase.OnPad, 30 * SimWorld.TicksPerSecond);
        Assert.Equal(AirPhase.OnPad, heli.AirPhase);

        var given = world.ScriptTransferUnit(heli.Id, 2)!; // the Supply order stays behind: the pad phase must not
        Assert.Equal(AirPhase.Flying, given.AirPhase);
        for (var i = 0; i < 10 * SimWorld.TicksPerSecond; i++)
            world.Step();
        Assert.Equal(AirPhase.Flying, given.AirPhase);
        Assert.Equal(SimWorld.CruiseBand, given.AirBand); // it climbed back by itself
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
    public void An_attack_taken_over_a_switched_off_pad_leaves_the_pad_phase_with_the_target_in_range()
    {
        var world = World();
        var centre = Centre(world, 1, 8, 8, powerNeeded: 50);
        world.SpawnStructure("EDBPP", 1, (4, 4), 0, Plant, [(4, 4), (5, 4), (4, 5), (5, 5)]);
        var heli = SpawnHeli(world, 14, 8);
        world.Step();
        world.Issue(new SetPowerCommand(1, centre.Id, false));
        world.ScriptSetAmmo(heli.Id, 0);
        RunUntil(world, () => heli.AirPhase == AirPhase.OnPad, 30 * SimWorld.TicksPerSecond);
        Assert.Equal(AirPhase.OnPad, heli.AirPhase);

        world.ScriptSetAmmo(heli.Id, 100); // the weapon is not dry: it does not break off again
        var pad = heli.Position.Cell;
        var target = world.SpawnUnit("TANK", 2, FixVec2.CellCenter(pad.X + 3, pad.Y), stats: Dummy()); // in range (5)
        world.Issue(new AttackCommand(1, [heli.Id], target.Id)); // taken: the centre does not work
        for (var i = 0; i < 3; i++)
            world.Step();

        Assert.Equal(UnitOrder.Attack, heli.Order);
        Assert.Equal(AirPhase.Flying, heli.AirPhase); // flies on instead of staying in the pad phase
    }

    [Fact]
    public void A_second_aircraft_waits_a_band_higher_for_a_pad_another_one_holds_and_is_served_after_it()
    {
        // The second cannot take the band below and tries again every 20 ticks (PAR.md, "Supply in the engine"): it is not served
        // over an occupied pad.
        var world = World();
        var centre = Centre(world, 1, 8, 8, powerNeeded: 50);
        world.SpawnStructure("EDBPP", 1, (4, 4), 0, Plant, [(4, 4), (5, 4), (4, 5), (5, 5)]);
        var first = SpawnHeli(world, 14, 8);
        var second = SpawnHeli(world, 14, 10);
        world.Step();
        Assert.True(centre.HasPower);
        world.Issue(new SetPowerCommand(1, centre.Id, false)); // the first waits over the pad
        world.ScriptSetAmmo(first.Id, 0);
        RunUntil(world, () => first.AirPhase == AirPhase.OnPad, 30 * SimWorld.TicksPerSecond);
        Assert.Equal(AirPhase.OnPad, first.AirPhase);
        Assert.Equal(0, first.AirBand);

        world.ScriptSetAmmo(second.Id, 0);
        RunUntil(world, () => second.Order == UnitOrder.Supply && second.Position.Cell == world.PadCellOf(centre), 30 * SimWorld.TicksPerSecond);
        for (var i = 0; i < 10 * SimWorld.TicksPerSecond; i++)
        {
            world.Step();
            Assert.NotEqual(AirPhase.OnPad, second.AirPhase);
        }

        Assert.Equal(AirPhase.PadDescending, second.AirPhase);
        Assert.True(second.AirBand > 0, $"band {second.AirBand}");
        Assert.Equal(0, second.Weapons[0].Ammo);

        world.Issue(new SetPowerCommand(1, centre.Id, true));
        RunUntil(world, () => first.Weapons[0].Ammo > 0, 5 * SimWorld.TicksPerSecond);
        Assert.Equal(4, first.Weapons[0].Ammo);
        RunUntil(world, () => second.Weapons[0].Ammo > 0, 30 * SimWorld.TicksPerSecond);
        Assert.Equal(4, second.Weapons[0].Ammo);
    }

    [Fact]
    public void A_disabled_aircraft_over_the_pad_does_not_keep_a_second_one_from_being_served()
    {
        // Paralysed over the pad (ion/electro hits, no recovery until repaired) it never leaves the pad phase: waiting for it would
        // never end, the second is served at its own band.
        var world = World();
        var centre = Centre(world, 1, 8, 8, powerNeeded: 50);
        world.SpawnStructure("EDBPP", 1, (4, 4), 0, Plant, [(4, 4), (5, 4), (4, 5), (5, 5)]);
        var first = SpawnHeli(world, 14, 8);
        var second = SpawnHeli(world, 14, 10);
        world.Step();
        world.Issue(new SetPowerCommand(1, centre.Id, false)); // the first waits over the pad
        world.ScriptSetAmmo(first.Id, 0);
        RunUntil(world, () => first.AirPhase == AirPhase.OnPad, 30 * SimWorld.TicksPerSecond);
        Assert.Equal(AirPhase.OnPad, first.AirPhase);
        typeof(Unit).GetProperty(nameof(Unit.Electronics))!.SetValue(first, Unit.ElectronicsCap); // no public setter; it does not recover
        Assert.True(first.IsDisabled);

        world.ScriptSetAmmo(second.Id, 0);
        RunUntil(world, () => second.Order == UnitOrder.Supply && second.Position.Cell == world.PadCellOf(centre), 30 * SimWorld.TicksPerSecond);
        world.Issue(new SetPowerCommand(1, centre.Id, true));
        RunUntil(world, () => second.Weapons[0].Ammo > 0, 30 * SimWorld.TicksPerSecond);
        Assert.Equal(4, second.Weapons[0].Ammo);
        Assert.Equal(AirPhase.OnPad, first.AirPhase); // the paralysed one still hangs there
    }

    [Fact]
    public void An_aircraft_served_over_the_pad_that_is_pushed_up_is_still_waited_for()
    {
        // Another aircraft crossing the pad pushes the served one up a band, a climb on the spot (SimWorld.Air): its bands are taken
        // all the same and it is still served there, so the second keeps waiting instead of being served in a band it overlaps.
        var world = World();
        var centre = Centre(world, 1, 8, 8, powerNeeded: 50);
        world.SpawnStructure("EDBPP", 1, (4, 4), 0, Plant, [(4, 4), (5, 4), (4, 5), (5, 5)]);
        var first = SpawnHeli(world, 14, 8);
        var second = SpawnHeli(world, 14, 10);
        world.Step();
        world.Issue(new SetPowerCommand(1, centre.Id, false)); // the first waits over the pad
        world.ScriptSetAmmo(first.Id, 0);
        RunUntil(world, () => first.AirPhase == AirPhase.OnPad, 30 * SimWorld.TicksPerSecond);
        world.ScriptSetAmmo(second.Id, 0);
        var pad = world.PadCellOf(centre);
        RunUntil(world, () => second.Order == UnitOrder.Supply && second.Position.Cell == pad, 30 * SimWorld.TicksPerSecond);
        RunUntil(world, () => second.AirPhase == AirPhase.PadDescending && second.AirBand < SimWorld.CruiseBand, 30 * SimWorld.TicksPerSecond);
        Assert.Equal(AirPhase.PadDescending, second.AirPhase);

        // The first, pushed up from band 0 to 1 (10 ticks), as a save would hold it; the second is told to look at the band below it now.
        var snapshot = JsonSerializer.Deserialize<WorldSnapshot>(JsonSerializer.Serialize(world.CaptureSnapshot()))!; // the text was just written
        var pushed = snapshot.Entities.Single(e => e.Id == first.Id).Activity!; // captured with the entity
        pushed.Band = 1;
        pushed.Step = $"{pad.X},{pad.Y},{pad.X},{pad.Y},640,640,0,{(int)StepKind.Vertical},0,0";
        pushed.Heights = "384,384,448"; // flat ground without heights: 384 and 64 a band
        snapshot.Entities.Single(e => e.Id == second.Id).Activity!.AirTimer = 0; // captured with the entity
        var copy = World();
        copy.ApplySnapshot(snapshot);
        var waiting = copy.Units.Single(u => u.Id == second.Id);
        Assert.True(copy.Units.Single(u => u.Id == first.Id).StepActive);
        Assert.Equal(4, waiting.AirBand); // moved off the bands the climb holds (0 to 2), not into the one below it (3)
        for (var i = 0; i < 6; i++)
        {
            copy.Step();
            Assert.Equal(AirPhase.PadDescending, waiting.AirPhase);
        }

        Assert.Equal(0, waiting.Weapons[0].Ammo);
    }

    [Fact]
    public void A_computer_players_aircraft_on_its_way_to_rearm_goes_on_to_the_attack_it_was_ordered_meanwhile()
    {
        // Ai\Helicopter refuses an attack with nothing left in its ammunition weapons; the platoon repeats it every 60 ticks in the
        // original, so the aircraft meets it after rearming: the port notes the target as the way back instead.
        var world = World();
        world.SetComputerPlayer(1);
        Centre(world, 1, 8, 8);
        var heli = SpawnHeli(world, 40, 30);
        var target = world.SpawnUnit("TANK", 2, FixVec2.CellCenter(43, 30), stats: Dummy());
        var other = world.SpawnUnit("TANK", 2, FixVec2.CellCenter(44, 32), stats: Dummy());
        world.Issue(new AttackCommand(1, [heli.Id], target.Id));
        RunUntil(world, () => heli.Order == UnitOrder.Supply, 60 * SimWorld.TicksPerSecond);
        Assert.Equal(UnitOrder.Supply, heli.Order);
        Assert.Equal(SupplyPhase.ToCenter, heli.SupplyPhase);

        world.Issue(new AttackCommand(1, [heli.Id], other.Id)); // refused: nothing in its ammunition weapons
        world.Step();
        Assert.Equal(UnitOrder.Supply, heli.Order);

        RunUntil(world, () => heli.Order != UnitOrder.Supply, 90 * SimWorld.TicksPerSecond);
        Assert.Equal(UnitOrder.Attack, heli.Order);
        Assert.Equal(other.Id, heli.AttackOrderTargetId); // the later order, not the one it broke off from
    }

    [Fact]
    public void An_attack_on_an_aircraft_it_cannot_hit_does_not_replace_the_target_a_rearming_computer_aircraft_goes_back_to()
    {
        // Ai\Helicopter refuses an airborne target without anti-air weapons: that has nothing to do with the empty ammunition, so it
        // leaves the way back (SimWorld.OrderAttack) alone.
        var world = World();
        world.SetComputerPlayer(1);
        Centre(world, 1, 8, 8);
        var heli = SpawnHeli(world, 40, 30, Heli(antiAir: false));
        var target = world.SpawnUnit("TANK", 2, FixVec2.CellCenter(43, 30), stats: Dummy());
        var flyer = world.SpawnUnit("EDUA11", 2, FixVec2.CellCenter(44, 32), stats: Heli());
        Assert.True(flyer.IsAirborne);
        world.Issue(new AttackCommand(1, [heli.Id], target.Id));
        RunUntil(world, () => heli.Order == UnitOrder.Supply, 60 * SimWorld.TicksPerSecond);
        Assert.Equal(UnitOrder.Supply, heli.Order);

        world.Issue(new AttackCommand(1, [heli.Id], flyer.Id)); // refused: it cannot hit an aircraft
        world.Step();
        Assert.Equal(UnitOrder.Supply, heli.Order);

        RunUntil(world, () => heli.Order != UnitOrder.Supply, 90 * SimWorld.TicksPerSecond);
        Assert.Equal(UnitOrder.Attack, heli.Order);
        Assert.Equal(target.Id, heli.AttackOrderTargetId); // still the one it broke off from
    }

    [Fact]
    public void An_idle_aircraft_parked_over_the_pad_does_not_keep_a_rearming_one_from_being_served()
    {
        // The aircraft in need of rounds hovers over the pad above an idle one that holds the band below it. Nothing ever moves the
        // idle one (an aircraft sinking over a pad pushes nobody), so waiting for it would never end: it is served at its own band.
        var world = World();
        var centre = Centre(world, 1, 8, 8);
        var pad = world.PadCellOf(centre);
        var parked = world.SpawnUnit("EDUA11", 1, FixVec2.CellCenter(pad.X, pad.Y), stats: Heli());
        typeof(Unit).GetProperty(nameof(Unit.AirBand))!.SetValue(parked, SimWorld.CruiseBand - 2); // no public setter: stood in for here
        var heli = SpawnHeli(world, pad.X, pad.Y);
        world.Step();
        Assert.True(heli.AirBand > parked.AirBand + 2, $"band {heli.AirBand}"); // above the parked one's bands
        world.ScriptSetAmmo(heli.Id, 0);

        RunUntil(world, () => heli.Weapons[0].Ammo > 0, 30 * SimWorld.TicksPerSecond);
        Assert.Equal(4, heli.Weapons[0].Ammo);
        Assert.Equal(pad, parked.Position.Cell); // the parked one was not touched
        Assert.Equal(SimWorld.CruiseBand - 2, parked.AirBand);
        Assert.Equal(UnitOrder.Idle, parked.Order);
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
    public void A_dry_aircraft_that_asked_is_not_in_a_centres_queue_and_no_transporter_loads_for_it()
    {
        // With a powered centre and its transporter, only the filter of RegisterSupplyRequests keeps the aircraft out of the queue.
        // The aircraft is paralysed, so it cannot rearm itself and stays dry.
        var world = World();
        var centre = Centre(world, 1, 8, 8);
        var transporter = world.SpawnUnit("EDUAS1", 1, FixVec2.CellCenter(12, 8), stats: new UnitStats
        {
            MaxHp = 900, Speed = Fix.FromInt(4), Movement = MovementClass.Air, Supply = new SupplyStats { Capacity = 500, PutTicks = 32, LoadTicks = 32 },
        });
        var heli = SpawnHeli(world, 24, 20);
        typeof(Unit).GetProperty(nameof(Unit.Electronics))!.SetValue(heli, Unit.ElectronicsCap); // no public setter; it does not recover
        world.ScriptSetAmmo(heli.Id, 0);
        typeof(Unit).GetProperty(nameof(Unit.SupplyRequested))!.SetValue(heli, true); // no public setter: asked, as a ground unit would
        Assert.True(centre.HasPower);
        for (var i = 0; i < 20 * SimWorld.TicksPerSecond; i++)
        {
            world.Step();
            Assert.Equal(0, centre.SupplyRequestCount);
            Assert.Equal(0, transporter.SupplyStock);
            Assert.NotEqual(UnitOrder.Supply, transporter.Order);
        }

        Assert.Equal(0, heli.Weapons[0].Ammo);
    }

    [Fact]
    public void A_refused_order_does_not_set_a_platoon_member_over_a_working_pad_apart()
    {
        var world = World();
        Centre(world, 1, 8, 8);
        var rearmed = SpawnHeli(world, 14, 8);
        var other = SpawnHeli(world, 16, 12);
        world.Issue(new CreatePlatoonCommand(1, [rearmed.Id, other.Id]));
        world.Step();
        world.ScriptSetAmmo(rearmed.Id, 0);
        RunUntil(world, () => rearmed.AirPhase == AirPhase.OnPad, 30 * SimWorld.TicksPerSecond);
        Assert.Equal(AirPhase.OnPad, rearmed.AirPhase);
        PlatoonMemberFlags Detached(Unit unit) => world.PlatoonOf(unit.Id)!.Members.First(m => m.UnitId == unit.Id).Flags & PlatoonMemberFlags.Detached;

        world.Issue(new LandCommand(1, [rearmed.Id])); // refused over a working pad
        world.Issue(new MoveCommand(1, [rearmed.Id], 40, 40)); // a partial order, refused too
        world.Step();
        Assert.Equal(UnitOrder.Supply, rearmed.Order);
        Assert.Equal(PlatoonMemberFlags.None, Detached(rearmed));

        world.Issue(new MoveCommand(1, [other.Id], 40, 40)); // taken: the one that obeys is set apart
        world.Step();
        Assert.NotEqual(PlatoonMemberFlags.None, Detached(other));
    }

    [Fact]
    public void A_computer_aircraft_on_its_way_to_rearm_with_another_weapon_loaded_takes_no_attack_either()
    {
        // The first weapon ran dry (it flies to rearm), the second still has rounds: the aircraft is not "empty" for Ai\Helicopter's
        // refusal, but the trip would start again within a script cycle, so the attack is noted for afterwards instead.
        var world = World();
        world.SetComputerPlayer(1);
        Centre(world, 1, 8, 8);
        var stats = new UnitStats
        {
            MaxHp = 300, Speed = Fix.FromRatio(20, 6), MoveDelay = 6, Movement = MovementClass.Air, TurnRate = 65536, SightRadius = 12,
            Weapons =
            [
                new WeaponStats { Id = "ROCKETS", Range = Fix.FromInt(5), Damage = 1, ShootDelay = 5, MagazineSize = 4, NeedsSupply = true, CanTargetAir = true },
                new WeaponStats { Id = "MISSILES", Range = Fix.FromInt(5), Damage = 1, ShootDelay = 5, MagazineSize = 100, NeedsSupply = true, CanTargetAir = true },
            ],
        };
        var heli = SpawnHeli(world, 40, 30, stats);
        var target = world.SpawnUnit("TANK", 2, FixVec2.CellCenter(43, 30), stats: Dummy());
        var other = world.SpawnUnit("TANK", 2, FixVec2.CellCenter(44, 32), stats: Dummy());
        world.Issue(new AttackCommand(1, [heli.Id], target.Id));
        RunUntil(world, () => heli.Order == UnitOrder.Supply, 60 * SimWorld.TicksPerSecond);
        Assert.Equal(UnitOrder.Supply, heli.Order);
        Assert.Equal(0, heli.Weapons[0].Ammo);
        Assert.True(heli.Weapons[1].Ammo > 0);
        Assert.Equal(SupplyPhase.ToCenter, heli.SupplyPhase);

        world.Issue(new AttackCommand(1, [heli.Id], other.Id)); // refused: it is on its way to rearm
        world.Step();
        Assert.Equal(UnitOrder.Supply, heli.Order);
        for (var i = 0; i < 2 * SimWorld.TicksPerSecond; i++)
        {
            world.Step();
            Assert.Equal(UnitOrder.Supply, heli.Order); // the trip is not broken off and started again
        }

        RunUntil(world, () => heli.Order != UnitOrder.Supply, 90 * SimWorld.TicksPerSecond);
        Assert.Equal(UnitOrder.Attack, heli.Order);
        Assert.Equal(other.Id, heli.AttackOrderTargetId); // the later order, noted for afterwards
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
