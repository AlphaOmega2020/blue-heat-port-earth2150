using System.Text.Json;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;
using Xunit;

namespace Earth2150.Simulation.Tests;

/// <summary>
/// Power networks with reach (SimWorld.Power, docs/formats/PAR.md "Power networks"), shields on buildings (SimWorld.Refit)
/// and the headquarters' automation modes, with the rules read from Earth2150.exe.
/// </summary>
public class PowerNetworkTests
{
    // ---------------------------------------------------------------- rules (ED and UCS data)

    /// <summary>EDBPP: 200 power, reach 10, connect 10.</summary>
    private static readonly UnitStats EdPlant = Building(new StructureStats { Role = StructureRole.PowerPlant, PowerProduced = 200, PowerRange = 10, ConnectRange = 10 });

    /// <summary>UCSBPP: 400 power, reach 8, connect 16, reactors as add-ons.</summary>
    private static readonly UnitStats UcsPlant = Building(new StructureStats
    {
        Role = StructureRole.PowerPlant, PowerProduced = 400, PowerRange = 8, ConnectRange = 16, AddOn = "REACTOR", MaxAddOns = 4,
    });

    private static readonly UnitStats Reactor = Building(new StructureStats { PowerProduced = 200, IsAddOn = true });

    /// <summary>UCSBET: no power, reach 8, connect 16.</summary>
    private static readonly UnitStats Transmitter = Building(new StructureStats { Transmitter = true, PowerRange = 8, ConnectRange = 16 }, hp: 150);

    /// <summary>LCBBA: a battery of 1000 (the test's scale).</summary>
    private static readonly UnitStats Battery = Building(new StructureStats { BatteryCapacity = 1000 });

    private static readonly UnitStats Consumer = Building(new StructureStats { PowerNeeded = 150 });
    private static readonly UnitStats Small = Building(new StructureStats { PowerNeeded = 50 });

    private static readonly ShieldStats SmallGen = new() { Id = "SMALLGEN", Level = 0, Max = 600, RegenTicks = 20, Cost = 100, RequiredResearch = [62] };
    private static readonly ShieldStats MediumGen = new() { Id = "MEDIUMGEN", Level = 1, Max = 1200, RegenTicks = 15, Cost = 200, RequiredResearch = [63] };
    private static readonly ShieldStats BigGen = new() { Id = "BIGGEN", Level = 2, Max = 1800, RegenTicks = 10, Cost = 400, RequiredResearch = [64] };

    private static readonly WeaponStats Gun = new() { Id = "GUN", Range = Fix.FromInt(6), Damage = 40, ShootDelay = 10, ShieldPiercing = true };
    private static readonly WeaponStats Laser = new() { Id = "LASER", Range = Fix.FromInt(6), Damage = 100, ShootDelay = 400, Energy = true };

    /// <summary>EDBBT-like tower: 900 HP, needs 20, one gun.</summary>
    private static readonly UnitStats Tower = new()
    {
        MaxHp = 900, Speed = Fix.Zero, Weapons = [Gun], ShieldOptions = [SmallGen, MediumGen, BigGen],
        Structure = new StructureStats { PowerNeeded = 20 },
    };

    private static readonly UnitStats Headquarters = Building(new StructureStats { PowerNeeded = 50, Headquarters = true });
    private static readonly UnitStats Tank = new() { MaxHp = 300, Speed = Fix.FromInt(2) };

    private static UnitStats Building(StructureStats structure, int hp = 2400) => new()
    {
        MaxHp = hp, Cost = 500, BuildTicks = 100, Speed = Fix.Zero, ShieldOptions = [SmallGen, MediumGen, BigGen], Structure = structure,
    };

    private static UnitStats Resolve(string type) => type switch
    {
        "EDBPP" => EdPlant,
        "UCSBPP" => UcsPlant,
        "REACTOR" => Reactor,
        "UCSBET" => Transmitter,
        "BATTERY" => Battery,
        "CONSUMER" => Consumer,
        "SMALL" => Small,
        "TOWER" => Tower,
        "HQ" => Headquarters,
        _ => Tank,
    };

    private static SimWorld World(int size = 80)
    {
        var world = new SimWorld(new NavGrid(size, size), seed: 21) { StatsResolver = Resolve };
        world.SetMoney(1, 10000);
        world.SetMoney(2, 10000);
        return world;
    }

    private static Unit Place(SimWorld world, string type, int x, int y, int owner = 1) =>
        world.SpawnStructure(type, owner, (x, y), 0, Resolve(type), [(x, y)]);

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

    // ---------------------------------------------------------------- reach and connections

    [Fact]
    public void The_distance_is_the_originals_octagonal_one_in_whole_cells()
    {
        var at = FixVec2.CellCenter(10, 10);
        Assert.Equal(10, SimWorld.PowerDistance(at, FixVec2.CellCenter(20, 10)));
        Assert.Equal(9, SimWorld.PowerDistance(at, FixVec2.CellCenter(16, 16))); // 6 + 6 / 2
        Assert.Equal(10, SimWorld.PowerDistance(at, FixVec2.CellCenter(17, 16))); // 7 + 6 / 2 = 10
        Assert.Equal(11, SimWorld.PowerDistance(at, FixVec2.CellCenter(18, 16))); // 8 + 3
    }

    [Fact]
    public void A_consumer_needs_a_plant_within_its_reach()
    {
        var world = World();
        var plant = Place(world, "EDBPP", 20, 20);
        var near = Place(world, "SMALL", 30, 20); // 10 cells: in reach
        var far = Place(world, "SMALL", 31, 20); // 11 cells: out of reach
        var log = Run(world, 1);
        Assert.Equal(plant.Id, plant.PowerNetwork);
        Assert.Equal(plant.Id, near.PowerNetwork);
        Assert.True(near.HasPower);
        Assert.Equal(0, far.PowerNetwork);
        Assert.False(far.HasPower);
        Assert.Contains(log, e => e is BuildingUnpowered { Cut: false } u && u.BuildingId == far.Id);
        Assert.Equal(SimWorld.PowerRetryTicks, far.PowerRetry);
        Assert.Equal(1, world.Player(1).Unpowered);
        Assert.Equal(100, world.Player(1).PowerNeeded); // the waiting one's demand counts too
    }

    [Fact]
    public void Transmitters_carry_a_network_and_join_networks_in_reach()
    {
        var world = World();
        var plant = Place(world, "UCSBPP", 10, 10);
        var other = Place(world, "UCSBPP", 50, 10); // 40 cells away: a network of its own
        var factory = Place(world, "CONSUMER", 30, 10); // 20 cells from either plant
        Run(world, 1);
        Assert.Equal(other.Id, other.PowerNetwork);
        Assert.Equal(0, factory.PowerNetwork);

        // A transmitter 14 cells from the first plant (connect 16) reaches the factory 6 cells on (reach 8).
        var link = Place(world, "UCSBET", 24, 10);
        Run(world, SimWorld.PowerRetryTicks + 1);
        Assert.Equal(plant.Id, link.PowerNetwork);
        Assert.Equal(plant.Id, factory.PowerNetwork);
        Assert.Equal(other.Id, other.PowerNetwork); // still apart: 26 cells to the transmitter

        // A second transmitter within 16 of both joins the two networks into the first one.
        var bridge = Place(world, "UCSBET", 38, 10);
        Run(world, 1);
        Assert.Equal(plant.Id, bridge.PowerNetwork);
        Assert.Equal(plant.Id, other.PowerNetwork);
        Assert.Equal(800, world.PowerBalance(plant.Id)!.Value.Production);
        Assert.Null(world.PowerBalance(other.Id));

        // Destroying the first transmitter takes the network apart; it forms again without it.
        world.ScriptKillUnit(link.Id);
        Run(world, 5);
        Assert.Equal(plant.Id, plant.PowerNetwork);
        Assert.Equal(other.Id, other.PowerNetwork); // the bridge is 28 cells from the first plant: the east half on its own
        Assert.Equal(other.Id, bridge.PowerNetwork);
        Assert.Equal(other.Id, factory.PowerNetwork); // 8 cells from the bridge
    }

    [Fact]
    public void A_network_takes_a_consumer_only_with_power_to_spare()
    {
        var world = World();
        Place(world, "EDBPP", 20, 20); // 200
        var first = Place(world, "CONSUMER", 22, 20); // 150
        var second = Place(world, "CONSUMER", 24, 20); // 150: 300 > 200
        var log = Run(world, 1);
        Assert.True(first.HasPower);
        Assert.False(second.HasPower);
        Assert.Contains(log, e => e is BuildingUnpowered u && u.BuildingId == second.Id);

        // A second plant in reach joins the network; the waiting consumer connects at its next try.
        Place(world, "EDBPP", 26, 22);
        Run(world, SimWorld.PowerRetryTicks);
        Assert.False(second.HasPower);
        Run(world, 1);
        Assert.True(second.HasPower);
        Assert.Equal(400, world.Player(1).PowerProduced);
        Assert.Equal(300, world.Player(1).PowerNeeded);
    }

    [Fact]
    public void An_overload_cuts_the_earliest_consumers_off()
    {
        var world = World();
        var plant = Place(world, "UCSBPP", 20, 20);
        var reactor = Place(world, "REACTOR", 22, 20);
        Assert.True(world.AttachAddOn(reactor.Id, plant.Id));
        var a = Place(world, "CONSUMER", 24, 20);
        var b = Place(world, "CONSUMER", 25, 20);
        var c = Place(world, "CONSUMER", 26, 20);
        var d = Place(world, "CONSUMER", 27, 20); // 4 × 150 = 600 = 400 + 200
        Run(world, 1);
        Assert.All([a, b, c, d], u => Assert.True(u.HasPower));

        // The reactor goes: 400 left for 600; the first that joined go until the rest fits.
        world.ScriptKillUnit(reactor.Id);
        var log = Run(world, 1);
        Assert.False(a.HasPower);
        Assert.False(b.HasPower);
        Assert.True(c.HasPower);
        Assert.True(d.HasPower);
        Assert.Equal(SimWorld.PowerCutTicks, a.PowerRetry);
        Assert.Equal(SimWorld.PowerCutTicks + 1, b.PowerRetry);
        Assert.Equal(2, log.Count(e => e is BuildingUnpowered { Cut: true }));
    }

    [Fact]
    public void Batteries_work_for_their_own_network_only()
    {
        var world = World();
        var west = Place(world, "UCSBPP", 10, 10);
        var battery = Place(world, "BATTERY", 12, 10);
        var westUser = Place(world, "CONSUMER", 14, 10);
        var east = Place(world, "UCSBPP", 60, 10);
        var eastUser = Place(world, "CONSUMER", 62, 10);
        Run(world, 1);
        Assert.Equal(west.Id, battery.PowerNetwork);
        Assert.Equal(250, battery.BatteryFlow); // the west surplus only: 400 − 150
        Run(world, 3);
        Assert.Equal(1000, battery.StoredEnergy); // 250 per tick, full after four

        // Two more consumers in the west (450 more): the battery's charge lets them join and covers 200 a tick.
        var x = Place(world, "CONSUMER", 15, 11);
        var y = Place(world, "CONSUMER", 16, 11);
        var z = Place(world, "CONSUMER", 17, 11);
        Run(world, 1);
        Assert.True(x.HasPower && y.HasPower && z.HasPower);
        Assert.Equal(-200, battery.BatteryFlow);
        Assert.Equal(800, battery.StoredEnergy);
        Assert.Equal(200, world.Player(1).BatteryPower);
        Run(world, 4);
        Assert.Equal(0, battery.StoredEnergy);
        Run(world, 1); // empty: the earliest consumers go
        Assert.False(westUser.HasPower);
        Assert.False(x.HasPower);
        Assert.True(y.HasPower && z.HasPower);
        // The east network never drew on the west battery.
        Assert.True(eastUser.HasPower);
        Assert.Equal(east.Id, eastUser.PowerNetwork);
    }

    /// <summary>LCBPP: no power of its own, reach 10, its solar cells as add-ons.</summary>
    private static readonly UnitStats LcPlant = Building(new StructureStats
    {
        Role = StructureRole.PowerPlant, PowerRange = 10, ConnectRange = 10, AddOn = "SOLARCELL", MaxAddOns = 10,
    });

    private static readonly UnitStats SolarCell = Building(new StructureStats { PowerProduced = 100, IsAddOn = true, Solar = true }, hp: 600);

    private static UnitStats SolarResolve(string type) => type switch { "LCBPP" => LcPlant, "SOLARCELL" => SolarCell, _ => Resolve(type) };

    /// <summary>An LC base: the plant with two solar cells (200), a battery (1000) and a consumer (150), at 09:00 with the battery full.</summary>
    private static (SimWorld World, Unit Plant, Unit Battery, Unit User) SolarBase()
    {
        var world = new SimWorld(new NavGrid(80, 80), seed: 21) { StatsResolver = SolarResolve };
        var plant = world.SpawnStructure("LCBPP", 1, (10, 10), 0, LcPlant, [(10, 10)]);
        foreach (var x in new[] { 11, 12 })
            Assert.True(world.AttachAddOn(world.SpawnStructure("SOLARCELL", 1, (x, 11), 0, SolarCell, [(x, 11)]).Id, plant.Id));
        var battery = Place(world, "BATTERY", 14, 10);
        var user = Place(world, "CONSUMER", 16, 10);

        // 09:00: both cells give 200, the base needs 150, the battery takes the 50 left.
        Run(world, 1);
        Assert.Equal(200, world.PlantOutput(plant));
        Assert.Equal(50, battery.BatteryFlow);
        Run(world, 19);
        Assert.Equal(1000, battery.StoredEnergy);
        return (world, plant, battery, user);
    }

    [Fact]
    public void At_night_solar_cells_give_nothing_and_the_battery_covers_the_base()
    {
        var (world, plant, battery, user) = SolarBase();

        // Midnight (a script's SetTime moves the clock the solar power reads).
        world.ScriptSetTime(0);
        Run(world, 1);
        Assert.True(user.HasPower);
        Assert.Equal(0, world.PlantOutput(plant));
        Assert.Equal(-150, battery.BatteryFlow); // the battery carries the base
        Assert.Equal(850, battery.StoredEnergy);
        Assert.Equal(150, world.Player(1).BatteryPower);
        Run(world, 6); // 150 a tick: empty after 6 more ticks (850 = 5 × 150 + 100)
        Assert.Equal(0, battery.StoredEnergy);
        Run(world, 1); // nothing left: the consumer is cut off
        Assert.False(user.HasPower);
    }

    [Fact]
    public void A_longer_day_gives_the_battery_a_longer_night_to_bridge()
    {
        var (world, plant, battery, user) = SolarBase();
        world.Issue(new SetDayClockCommand(1, 2 * SimWorld.TicksPerDay, TimeOfDay: 0)); // twice the original's day, midnight
        Run(world, 1);
        Assert.Equal(2 * SimWorld.TicksPerDay, world.DayLengthTicks);
        Assert.Equal(2000, world.BatteryCapacityOf(battery.Stats.Structure!)); // a day's worth: twice as much
        Assert.Equal(0, world.PlantOutput(plant));
        Assert.Equal(2000 - 150, battery.StoredEnergy); // as full as before (2000), then the first tick of the night
        Assert.True(user.HasPower);

        // Back to the original's day: the battery keeps how full it is.
        world.SetDayLength(SimWorld.TicksPerDay);
        Assert.Equal(1000, world.BatteryCapacityOf(battery.Stats.Structure!));
        Assert.Equal(925, battery.StoredEnergy);
    }

    [Fact]
    public void A_battery_charged_above_the_original_days_capacity_survives_a_snapshot()
    {
        var (world, _, battery, _) = SolarBase();
        world.Issue(new SetDayClockCommand(1, 2 * SimWorld.TicksPerDay)); // twice the original's day: the capacity doubles
        Run(world, 60); // by day: the surplus fills the battery up to the new capacity
        Assert.Equal(2000, world.BatteryCapacityOf(battery.Stats.Structure!));
        Assert.True(battery.StoredEnergy > battery.Stats.Structure!.BatteryCapacity); // above what the original's day holds

        var copy = new SimWorld(new NavGrid(80, 80), seed: 21) { StatsResolver = SolarResolve };
        copy.ApplySnapshot(world.CaptureSnapshot());
        var copied = copy.Find(battery.Id)!; // the same unit id: a snapshot keeps ids
        Assert.Equal(battery.StoredEnergy, copied.StoredEnergy);
        Assert.Equal(world.DayLengthTicks, copy.DayLengthTicks);
        Assert.Equal(world.StateHash(), copy.StateHash());
        Run(world, 100);
        Run(copy, 100);
        Assert.Equal(battery.StoredEnergy, copied.StoredEnergy);
        Assert.Equal(world.StateHash(), copy.StateHash());
    }

    [Fact]
    public void A_battery_charge_rescaled_by_the_day_never_exceeds_the_rounded_capacity()
    {
        // A battery of 10: at the shortest day (1200 ticks) its capacity is 10 × 1200 / 16384 = 0, clamped to 1, and a charge of 1
        // goes back to the original's day as 1 × 16384 / 1200 = 13, above the capacity of 10. It is clamped to it, so a snapshot
        // (which clips the charge to the capacity) restores the same stored energy and hash.
        var small = Building(new StructureStats { BatteryCapacity = 10 });
        UnitStats Resolver(string type) => type == "BATTERY" ? small : SolarResolve(type);
        var world = new SimWorld(new NavGrid(80, 80), seed: 21) { StatsResolver = Resolver };
        var plant = world.SpawnStructure("LCBPP", 1, (10, 10), 0, LcPlant, [(10, 10)]);
        foreach (var x in new[] { 11, 12 })
            Assert.True(world.AttachAddOn(world.SpawnStructure("SOLARCELL", 1, (x, 11), 0, SolarCell, [(x, 11)]).Id, plant.Id));
        var battery = world.SpawnStructure("BATTERY", 1, (14, 10), 0, small, [(14, 10)]);
        Run(world, 20); // 09:00, the cells give 200 and nothing is needed: the battery fills up
        Assert.Equal(10, battery.StoredEnergy);

        world.SetDayLength(SimWorld.MinDayLengthTicks);
        Assert.Equal(1, world.BatteryCapacityOf(small.Structure!));
        Run(world, 5); // by day: it fills up to the clamped capacity
        Assert.Equal(1, battery.StoredEnergy);

        world.SetDayLength(SimWorld.TicksPerDay);
        Assert.Equal(10, world.BatteryCapacityOf(small.Structure!));
        Assert.True(battery.StoredEnergy <= world.BatteryCapacityOf(small.Structure!)); // not 13

        var copy = new SimWorld(new NavGrid(80, 80), seed: 21) { StatsResolver = Resolver };
        copy.ApplySnapshot(world.CaptureSnapshot());
        var copied = copy.Find(battery.Id)!;
        Assert.Equal(battery.StoredEnergy, copied.StoredEnergy);
        Assert.Equal(world.StateHash(), copy.StateHash());
    }

    [Fact]
    public void A_tower_without_power_does_not_fire()
    {
        var world = World();
        var tower = Place(world, "TOWER", 40, 40);
        var enemy = world.SpawnUnit("TANK", 2, FixVec2.CellCenter(43, 40), stats: Tank);
        Run(world, 40);
        Assert.False(tower.HasPower);
        Assert.Equal(enemy.Stats.MaxHp, enemy.Hp);

        Place(world, "EDBPP", 34, 40);
        Run(world, SimWorld.PowerRetryTicks + 40);
        Assert.True(tower.HasPower);
        Assert.True(enemy.Hp < enemy.Stats.MaxHp);
    }

    [Fact]
    public void Switching_a_building_off_takes_it_out_of_its_network()
    {
        var world = World();
        Place(world, "EDBPP", 20, 20);
        var first = Place(world, "CONSUMER", 22, 20);
        var second = Place(world, "CONSUMER", 24, 20);
        Run(world, 1);
        Assert.False(second.HasPower);
        world.Issue(new SetPowerCommand(1, first.Id, false));
        Run(world, SimWorld.PowerRetryTicks + 1);
        Assert.True(first.PowerOff);
        Assert.False(first.HasPower);
        Assert.True(second.HasPower); // the freed power went to the waiting one
        Assert.Equal(0, world.Player(1).Unpowered); // switched off does not count as waiting
        world.Issue(new SetPowerCommand(1, first.Id, true));
        Run(world, 2);
        Assert.False(first.PowerOff);
        Assert.False(first.HasPower); // no power to spare now
    }

    [Fact]
    public void Networks_belong_to_their_player()
    {
        var world = World();
        Place(world, "EDBPP", 20, 20, owner: 1);
        var foreign = Place(world, "SMALL", 22, 20, owner: 2);
        Run(world, 1);
        Assert.False(foreign.HasPower);
    }

    [Fact]
    public void The_network_state_is_hashed_and_survives_a_world_snapshot()
    {
        var world = World();
        var plant = Place(world, "UCSBPP", 10, 10);
        Place(world, "UCSBET", 24, 10);
        Place(world, "BATTERY", 12, 12);
        Place(world, "CONSUMER", 14, 10);
        Place(world, "CONSUMER", 30, 10);
        var off = Place(world, "SMALL", 16, 10);
        var hq = Place(world, "HQ", 18, 12);
        world.Issue(new SetPowerCommand(1, off.Id, false));
        world.Issue(new HeadquartersCommand(1, hq.Id, HeadquartersMode.Research));
        Run(world, 30);
        Place(world, "CONSUMER", 31, 11); // waiting for its first try
        Run(world, 3);

        var json = JsonSerializer.Serialize(world.CaptureSnapshot());
        var copy = World();
        copy.ApplySnapshot(JsonSerializer.Deserialize<WorldSnapshot>(json)!);
        Assert.Equal(world.StateHash(), copy.StateHash());
        Assert.Equal(plant.Id, copy.Find(plant.Id)!.PowerNetwork);
        Assert.Equal(HeadquartersMode.Research, copy.Find(hq.Id)!.HeadquartersMode);
        Run(world, 200);
        Run(copy, 200);
        Assert.Equal(world.StateHash(), copy.StateHash());

        // The same world built twice runs the same.
        var a = World();
        var b = World();
        foreach (var w in new[] { a, b })
        {
            Place(w, "UCSBPP", 10, 10);
            Place(w, "UCSBET", 24, 10);
            Place(w, "CONSUMER", 30, 10);
            Place(w, "CONSUMER", 31, 12);
            Place(w, "CONSUMER", 29, 12);
        }

        Run(a, 300);
        Run(b, 300);
        Assert.Equal(a.StateHash(), b.StateHash());
    }

    // ---------------------------------------------------------------- shields on buildings

    [Fact]
    public void A_building_shield_costs_the_difference_and_comes_charged()
    {
        var world = World();
        var tower = Place(world, "TOWER", 20, 20);
        Run(world, 1);
        world.Issue(new SetBuildingShieldCommand(1, tower.Id, 0));
        Run(world, 1);
        Assert.Null(tower.ShieldGenerator); // not researched
        Assert.Equal(10000, world.Player(1).Money);

        world.GrantResearch(1, 62);
        world.GrantResearch(1, 63);
        world.Issue(new SetBuildingShieldCommand(1, tower.Id, 0));
        Run(world, 1);
        Assert.Equal("SMALLGEN", tower.ShieldGenerator?.Id);
        Assert.Equal(600, tower.Shield);
        Assert.Equal(10000 - 100, world.Player(1).Money);

        world.Issue(new SetBuildingShieldCommand(1, tower.Id, 1)); // the difference: 200 − 100
        Run(world, 1);
        Assert.Equal(1200, tower.Shield);
        Assert.Equal(10000 - 200, world.Player(1).Money);

        world.Issue(new SetBuildingShieldCommand(1, tower.Id, 2)); // big: not researched
        Run(world, 1);
        Assert.Equal("MEDIUMGEN", tower.ShieldGenerator?.Id);

        world.Issue(new SetBuildingShieldCommand(1, tower.Id, 0)); // smaller: the difference back (0x411BCC, 0x4C9110)
        Run(world, 1);
        Assert.Equal("SMALLGEN", tower.ShieldGenerator?.Id);
        Assert.Equal(10000 - 100, world.Player(1).Money);

        world.Issue(new SetBuildingShieldCommand(1, tower.Id, -1)); // removed: nothing back
        Run(world, 1);
        Assert.Null(tower.ShieldGenerator);
        Assert.Equal(0, tower.Shield);
        Assert.Equal(10000 - 100, world.Player(1).Money);

        world.SetMoney(1, 50);
        world.Issue(new SetBuildingShieldCommand(1, tower.Id, 0));
        Run(world, 1);
        Assert.Null(tower.ShieldGenerator); // without the credits nothing happens
    }

    [Fact]
    public void Building_shields_absorb_energy_one_for_one_and_regenerate_a_point_per_step()
    {
        var world = World();
        var tower = Place(world, "TOWER", 20, 20);
        world.GrantResearch(1, 62);
        world.Issue(new SetBuildingShieldCommand(1, tower.Id, 0));
        Run(world, 1);
        var shooter = world.SpawnUnit("LASERTANK", 2, FixVec2.CellCenter(17, 20), stats: new UnitStats { MaxHp = 100000, SightRadius = 8, Weapons = [Laser] });
        world.Issue(new AttackCommand(2, [shooter.Id], tower.Id));
        Run(world, 12);
        Assert.Equal(tower.Stats.MaxHp, tower.Hp);
        Assert.InRange(tower.Shield, 500, 501); // 600 − 100, perhaps one point back
        world.ScriptKillUnit(shooter.Id);
        var before = tower.Shield;
        Run(world, 200);
        Assert.Equal(before + 10, tower.Shield); // one point per ReloadTime (20 ticks)

        // Physical damage passes the shield.
        var gunner = world.SpawnUnit("GUNNER", 2, FixVec2.CellCenter(17, 20), stats: new UnitStats { MaxHp = 100000, SightRadius = 8, Weapons = [Gun] });
        world.Issue(new AttackCommand(2, [gunner.Id], tower.Id));
        var shield = tower.Shield;
        Run(world, 30);
        Assert.True(tower.Hp < tower.Stats.MaxHp);
        Assert.True(tower.Shield >= shield);
        world.ScriptKillUnit(gunner.Id);
    }

    [Fact]
    public void Building_shields_and_upgrades_survive_a_snapshot()
    {
        var world = World();
        var tower = Place(world, "TOWER", 20, 20);
        world.GrantResearch(1, 62);
        world.Issue(new SetBuildingShieldCommand(1, tower.Id, 0));
        Run(world, 3);
        var copy = World();
        copy.ApplySnapshot(world.CaptureSnapshot());
        Assert.Equal("SMALLGEN", copy.Find(tower.Id)!.ShieldGenerator?.Id);
        Assert.Equal(600, copy.Find(tower.Id)!.Shield);
        Assert.Equal(tower.PowerRetry, copy.Find(tower.Id)!.PowerRetry);
    }

    [Fact]
    public void A_building_handed_over_by_a_script_keeps_its_shield_and_energy_and_joins_the_new_owners_network()
    {
        var world = World();
        var plant = Place(world, "UCSBPP", 20, 20);
        var link = Place(world, "UCSBET", 34, 20);
        var tower = Place(world, "TOWER", 22, 20);
        var battery = Place(world, "BATTERY", 21, 22);
        var theirs = Place(world, "UCSBPP", 60, 20, owner: 2);
        Place(world, "UCSBET", 46, 20, owner: 2);
        world.GrantResearch(1, 62);
        world.Issue(new SetBuildingShieldCommand(1, tower.Id, 0));
        Run(world, 10);
        Assert.Equal(plant.Id, link.PowerNetwork);
        Assert.True(battery.StoredEnergy > 0);

        var givenTower = world.ScriptTransferUnit(tower.Id, 2)!;
        var givenBattery = world.ScriptTransferUnit(battery.Id, 2)!;
        var givenLink = world.ScriptTransferUnit(link.Id, 2)!;
        Assert.Equal("SMALLGEN", givenTower.ShieldGenerator?.Id);
        Assert.Equal(600, givenTower.Shield);
        Assert.Equal(battery.StoredEnergy, givenBattery.StoredEnergy);
        Run(world, 3);
        // The old owner's network is rebuilt without them; the transmitter (12 cells from player 2's) joins player 2's.
        Assert.Equal(plant.Id, plant.PowerNetwork);
        Assert.Equal(1, world.PowerBalance(plant.Id)!.Value.Members);
        Assert.Equal(theirs.Id, givenLink.PowerNetwork);
        Assert.Equal(0, givenTower.PowerNetwork); // 12 cells from the transmitter it got (reach 8): no power
    }

    // ---------------------------------------------------------------- headquarters

    [Fact]
    public void Headquarters_run_one_mode_each_and_only_with_power()
    {
        var world = World();
        var hq = Place(world, "HQ", 20, 20);
        var second = Place(world, "HQ", 24, 20);
        Run(world, 1);
        world.Issue(new HeadquartersCommand(1, hq.Id, HeadquartersMode.Research));
        Run(world, 1);
        Assert.Equal(HeadquartersMode.Research, world.HeadquartersModes(1));
        Assert.Equal(HeadquartersMode.None, world.ActiveHeadquartersModes(1)); // no power plant yet

        Place(world, "EDBPP", 22, 22);
        Run(world, SimWorld.PowerRetryTicks + 1);
        Assert.Equal(HeadquartersMode.Research, world.ActiveHeadquartersModes(1));

        // The same mode on a second headquarters is refused; another one is taken; a new one replaces the old.
        world.Issue(new HeadquartersCommand(1, second.Id, HeadquartersMode.Research));
        world.Issue(new HeadquartersCommand(1, second.Id, HeadquartersMode.Defence));
        Run(world, 1);
        Assert.Equal(HeadquartersMode.Defence, second.HeadquartersMode);
        world.Issue(new HeadquartersCommand(1, hq.Id, HeadquartersMode.CannonsAuto));
        Run(world, 1);
        Assert.Equal(HeadquartersMode.CannonsAuto | HeadquartersMode.Defence, world.ActiveHeadquartersModes(1));

        // Stop; another player's command does nothing; a destroyed headquarters takes its mode with it.
        world.Issue(new HeadquartersCommand(1, hq.Id, HeadquartersMode.None));
        world.Issue(new HeadquartersCommand(2, second.Id, HeadquartersMode.None));
        Run(world, 1);
        Assert.Equal(HeadquartersMode.Defence, world.HeadquartersModes(1));
        world.ScriptKillUnit(second.Id);
        Run(world, 2);
        Assert.Equal(HeadquartersMode.None, world.HeadquartersModes(1));
    }

    // ---------------------------------------------------------------- the batteries a solar base needs (SimWorld.SolarShortfall)

    [Fact]
    public void The_solar_shortfall_counts_the_dawn_and_dusk_ramps_as_well_as_the_dark_steps()
    {
        // 26 cells of 100 against a need of 1050: 117 dark steps of 1050 (122,850), the dawn ramp (steps 71-80: 4,780) and the
        // dusk ramp (steps 198-209: 5,944) where the cells give less; 133,574 power-steps × 64 ticks of a step.
        var shortfall = SimWorld.SolarShortfall(1050, 2600, SimWorld.TicksPerDay);
        Assert.Equal(8_548_736, shortfall);
        // The dark steps alone fall short of one battery's 8,192,000 (500 × the original's day), the ramps take it over.
        Assert.True(117L * 1050 * 64 < 500L * SimWorld.TicksPerDay);
        Assert.True(shortfall > 500L * SimWorld.TicksPerDay);
    }

    [Fact]
    public void The_solar_shortfall_is_nothing_without_a_need_or_with_the_clock_stopped_and_all_of_it_without_cells()
    {
        Assert.Equal(0, SimWorld.SolarShortfall(0, 2600, SimWorld.TicksPerDay));
        Assert.Equal(0, SimWorld.SolarShortfall(-5, 2600, SimWorld.TicksPerDay));
        Assert.Equal(0, SimWorld.SolarShortfall(1050, 2600, 0));
        Assert.Equal(1050L * SimWorld.TicksPerDay, SimWorld.SolarShortfall(1050, 0, SimWorld.TicksPerDay)); // need × L
        // Cells so large that the first step of the dawn covers the need: only the 117 dark steps are short.
        Assert.Equal(117L * 1050 * 64, SimWorld.SolarShortfall(1050, 1_000_000, SimWorld.TicksPerDay));
    }

    [Fact]
    public void The_solar_shortfall_grows_with_the_length_of_day()
    {
        var one = SimWorld.SolarShortfall(1050, 2600, SimWorld.TicksPerDay);
        Assert.Equal(2 * one, SimWorld.SolarShortfall(1050, 2600, 2 * SimWorld.TicksPerDay));
        Assert.Equal(3 * one, SimWorld.SolarShortfall(1050, 2600, 3 * SimWorld.TicksPerDay));
    }
}
