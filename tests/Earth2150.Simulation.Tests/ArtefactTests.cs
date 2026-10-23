using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;
using Xunit;

namespace Earth2150.Simulation.Tests;

/// <summary>
/// Artefacts (SimWorld.Artefacts, Earth2150.exe 0x416710): a vehicle on the cell at the artefact's check (every 11 ticks)
/// gets the effects of its mask, the artefact goes when something changed and comes back after RespawnTime / 4 ticks;
/// mission artefacts go to the script; same input, same world.
/// </summary>
public class ArtefactTests
{
    private static readonly ArtefactStats Ammo = new(ArtefactEffects.RegenerateExternalAmmo, 0, 6000);
    private static readonly ArtefactStats Energy = new(ArtefactEffects.RegenerateShield | ArtefactEffects.RegenerateEnergyAmmo, 0, 6000);
    private static readonly ArtefactStats MaxHp = new(ArtefactEffects.RegenerateHp, 0, 30000);
    private static readonly ArtefactStats Money = new(ArtefactEffects.GiveMoney, 10000, -1);
    private static readonly ArtefactStats Shield = new(ArtefactEffects.GiveShieldGenerator, 2, -1);

    private static SimWorld World() => new(new NavGrid(32, 32), seed: 7);

    private static readonly ShieldStats[] Shields =
    [
        new() { Id = "SHIELD_S", Level = 0, Max = 100 },
        new() { Id = "SHIELD_M", Level = 1, Max = 200 },
        new() { Id = "SHIELD_B", Level = 2, Max = 400 },
    ];

    private static Unit Tank(SimWorld world, int owner, int x, int y, MovementClass movement = MovementClass.Ground, int laserReload = 20) =>
        world.SpawnUnit("TANK", owner, FixVec2.CellCenter(x, y), stats: new UnitStats
        {
            MaxHp = 500, Speed = Fix.FromInt(1), Movement = movement,
            ShieldOptions = Shields,
            Weapons =
            [
                new WeaponStats { Id = "ROCKETS", Range = Fix.FromInt(5), Damage = 10, MagazineSize = 8, NeedsSupply = true },
                new WeaponStats { Id = "LASER", Slot = 1, Range = Fix.FromInt(5), Damage = 10, MagazineSize = 6, Regenerates = true, ReloadDelay = laserReload },
            ],
        });

    private static List<SimEvent> Run(SimWorld world, int ticks)
    {
        var events = new List<SimEvent>();
        for (var i = 0; i < ticks; i++)
        {
            world.Step();
            events.AddRange(world.Events);
        }

        return events;
    }

    [Fact]
    public void An_artefact_looks_for_a_vehicle_eleven_ticks_after_it_appeared_and_then_every_eleven()
    {
        var world = World();
        var artefact = world.PlaceArtefact("NEAMONEY", 5, 5, stats: Money);
        Tank(world, 1, 5, 5);
        var events = Run(world, SimWorld.ArtefactCheckInterval - 1);
        Assert.Empty(events.OfType<ArtefactTaken>());
        world.Step();
        var taken = Assert.Single(world.Events.OfType<ArtefactTaken>());
        Assert.Equal(artefact.Id, taken.ArtefactId);
        Assert.Equal(SimWorld.ArtefactCheckInterval - 1, taken.Tick);
        Assert.Equal(10000, world.Player(1).Money);
        Assert.Empty(world.Artefacts);
        Assert.Equal(0, world.PendingArtefactRespawns); // RespawnTime -1: gone for good
    }

    [Fact]
    public void Ammunition_artefact_refills_the_supply_weapons_and_comes_back_after_a_quarter_of_its_respawn_time()
    {
        var world = World();
        world.PlaceArtefact("NEAAMMO", 6, 6, stats: Ammo);
        var tank = Tank(world, 2, 6, 6);
        world.ScriptSetAmmo(tank.Id, 0);
        Run(world, SimWorld.ArtefactCheckInterval);
        Assert.Equal(8, tank.Weapons[0].Ammo);
        Assert.Empty(world.Artefacts);
        Assert.Equal(1, world.PendingArtefactRespawns);

        // 6000 / artefactRespawnDivide 4 = 1500 ticks; placed again on the tick its countdown has run out.
        var taken = world.Tick - 1;
        while (world.Artefacts.Count == 0)
            world.Step();
        Assert.Equal(6000 / 4 + 1, world.Tick - 1 - taken);
        var again = Assert.Single(world.Artefacts);
        Assert.Equal((6, 6), (again.X, again.Y));
    }

    [Fact]
    public void A_full_unit_leaves_the_artefact_lying_a_damaged_one_takes_it()
    {
        var world = World();
        world.PlaceArtefact("NEAMAXHP", 4, 4, stats: MaxHp);
        var tank = Tank(world, 1, 4, 4);
        Run(world, 3 * SimWorld.ArtefactCheckInterval);
        Assert.Single(world.Artefacts); // nothing to repair

        world.ScriptDamageUnit(tank.Id, 300);
        var events = Run(world, SimWorld.ArtefactCheckInterval);
        Assert.Single(events.OfType<ArtefactTaken>());
        Assert.Equal(500, tank.Hp);
        Assert.Empty(world.Artefacts);
    }

    [Fact]
    public void Energy_artefact_recharges_energy_weapons_ammunition_artefact_the_supplied_ones()
    {
        var world = World();
        var tank = Tank(world, 1, 4, 4, laserReload: 100000);
        var dummy = world.SpawnUnit("DUMMY", 2, FixVec2.CellCenter(6, 4), stats: new UnitStats { MaxHp = 100000, Speed = Fix.Zero });
        Run(world, 200);
        Assert.True(tank.Weapons[0].Ammo < 8 && tank.Weapons[1].Ammo < 6, $"ammo {tank.Weapons[0].Ammo}, battery {tank.Weapons[1].Ammo}");
        world.ScriptKillUnit(dummy.Id);
        world.Step();
        var rockets = tank.Weapons[0].Ammo;

        world.PlaceArtefact("NEAENERGY", 4, 4, stats: Energy);
        Run(world, SimWorld.ArtefactCheckInterval);
        Assert.Empty(world.Artefacts);
        Assert.Equal(6, tank.Weapons[1].Ammo);
        Assert.Equal(rockets, tank.Weapons[0].Ammo); // not external ammunition

        world.PlaceArtefact("NEAAMMO", 4, 4, stats: Ammo);
        Run(world, SimWorld.ArtefactCheckInterval);
        Assert.Equal(8, tank.Weapons[0].Ammo);
    }

    [Fact]
    public void Shield_artefact_fits_a_generator_up_to_the_chassis_biggest_and_not_twice()
    {
        var world = World();
        world.PlaceArtefact("NEAGIVESHIELD", 8, 8, stats: Shield);
        world.PlaceArtefact("NEAGIVESHIELD", 9, 8, stats: Shield);
        var tank = Tank(world, 1, 8, 8);
        Run(world, SimWorld.ArtefactCheckInterval);
        Assert.Equal("SHIELD_B", tank.ShieldGenerator?.Id);
        Assert.Equal(400, tank.Shield);
        Assert.Single(world.Artefacts);

        world.Issue(new MoveCommand(1, [tank.Id], 9, 8));
        Run(world, 60);
        Assert.Single(world.Artefacts); // already the biggest generator
    }

    [Fact]
    public void Show_map_artefact_explores_the_whole_layer_for_the_owner()
    {
        var world = World();
        world.PlaceArtefact("NEASHOWMAP0", 2, 2, stats: new ArtefactStats(ArtefactEffects.ShowMap, 0, -1));
        Tank(world, 3, 2, 2);
        Assert.False(world.IsExplored(3, 31, 31));
        Run(world, SimWorld.ArtefactCheckInterval);
        Assert.True(world.IsExplored(3, 31, 31));
        Assert.False(world.IsExplored(4, 31, 31));
    }

    [Fact]
    public void Aircraft_in_flight_and_walls_do_not_pick_up_a_building_standing_there_does()
    {
        var world = World();
        world.PlaceArtefact("NEAMONEY", 5, 5, stats: Money);
        world.PlaceArtefact("NEAMONEY", 9, 5, stats: Money);
        world.PlaceArtefact("NEAMONEY", 13, 5, stats: Money);
        Tank(world, 1, 5, 5, MovementClass.Air);
        world.SpawnStructure("EDWALL0", 2, (9, 5), 0, new UnitStats { MaxHp = 50, Speed = Fix.Zero, Structure = new StructureStats(), Works = WorksKind.Wall }, [(9, 5)]);
        Run(world, 3 * SimWorld.ArtefactCheckInterval);
        Assert.Equal(3, world.Artefacts.Count);
        Assert.Equal(0, world.Player(1).Money + world.Player(2).Money);

        // The original takes any object of its unit classes on the cell, buildings too (class 0x10101).
        world.SpawnStructure("EDBPP", 3, (13, 5), 0, new UnitStats { MaxHp = 500, Speed = Fix.Zero, Structure = new StructureStats() }, [(13, 5)]);
        Run(world, SimWorld.ArtefactCheckInterval);
        Assert.Equal(10000, world.Player(3).Money);
        Assert.Equal(2, world.Artefacts.Count);
    }

    [Fact]
    public void Respawn_time_zero_keeps_the_artefact_on_the_map()
    {
        var world = World();
        world.PlaceArtefact("REPAIR", 5, 5, stats: new ArtefactStats(ArtefactEffects.RegenerateHp, 0, 0));
        var tank = Tank(world, 1, 5, 5);
        world.ScriptDamageUnit(tank.Id, 100);
        var events = Run(world, SimWorld.ArtefactCheckInterval);
        var taken = Assert.Single(events.OfType<ArtefactTaken>());
        Assert.False(taken.Removed);
        Assert.Single(world.Artefacts);
    }

    [Fact]
    public void Mission_artefacts_ask_the_script_and_go_only_when_taken()
    {
        var world = World();
        var artefact = world.PlaceArtefact("NEASPECIAL1", 7, 7, number: 3, specialType: 1);
        var tank = Tank(world, 2, 7, 7);
        var events = Run(world, SimWorld.ArtefactCheckInterval);
        var visit = Assert.Single(events.OfType<ArtefactVisited>());
        Assert.Equal((artefact.Id, 3, tank.Id, 2), (visit.ArtefactId, visit.Number, visit.UnitId, visit.Player));
        Assert.Single(world.Artefacts); // no script decided

        Assert.True(world.TakeArtefact(artefact.Id, tank.Id));
        Assert.Empty(world.Artefacts);
        world.Step();
        var taken = Assert.Single(world.Events.OfType<ArtefactTaken>()); // with the next step's events
        Assert.Equal((1, 2), (taken.SpecialType, taken.Player));
    }

    [Fact]
    public void Same_input_same_world()
    {
        ulong Play()
        {
            var world = World();
            world.PlaceArtefact("NEAAMMO", 6, 6, stats: Ammo);
            world.PlaceArtefact("NEAMONEY", 10, 6, stats: Money);
            var a = Tank(world, 1, 2, 6);
            var b = Tank(world, 2, 14, 6);
            world.ScriptSetAmmo(a.Id, 0);
            world.Issue(new MoveCommand(1, [a.Id], 10, 6));
            world.Issue(new MoveCommand(2, [b.Id], 6, 6));
            Run(world, 400);
            return world.StateHash();
        }

        Assert.Equal(Play(), Play());
    }
}
