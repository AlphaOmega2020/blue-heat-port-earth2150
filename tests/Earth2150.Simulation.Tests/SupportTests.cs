using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;
using Xunit;

namespace Earth2150.Simulation.Tests;

/// <summary>Repair units, supply transporters and supply centres (SimWorld.Support).</summary>
public class SupportTests
{
    // EDREPAIR1: 5 HP and 5 ticks of disabling every 4 ticks, repairs units and buildings.
    private static readonly RepairStats RepTure = new() { Id = "EDREPAIR1", HpPerStep = 5, ElectronicsPerStep = 5, TicksPerStep = 4 };

    private static UnitStats Repairer() => new() { MaxHp = 600, Speed = Fix.FromInt(2), Repair = RepTure };

    private static UnitStats Tank(int hp = 900, int magazine = 10, int roundCost = 0) => new()
    {
        MaxHp = hp, Speed = Fix.FromInt(2),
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

    private static UnitStats SupplyCentre() => new()
    {
        MaxHp = 2400, Speed = Fix.Zero, Structure = new StructureStats { Role = StructureRole.SupplyCenter },
    };

    private static UnitStats Dummy() => new() { MaxHp = 1_000_000, Speed = Fix.Zero };

    private static SimWorld World() => new(new NavGrid(48, 48), seed: 21);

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

    private static Unit Centre(SimWorld world, int player, int x, int y) =>
        world.SpawnStructure("EDBAB", player, (x, y), 0, SupplyCentre(), [(x, y), (x + 1, y), (x, y + 1), (x + 1, y + 1)]);

    /// <summary>Fires at an indestructible dummy until every ammunition weapon is empty.</summary>
    private static void EmptyMagazines(SimWorld world, Unit unit)
    {
        var dummy = world.SpawnUnit("DUMMY", 9, unit.Position + new FixVec2(Fix.FromInt(3), Fix.Zero), stats: Dummy());
        for (var i = 0; i < 3000 && unit.Weapons.Any(w => w.Ammo > 0); i++)
            world.Step();
        Assert.All(unit.Weapons, w => Assert.Equal(0, w.Ammo));
        world.ScriptKillUnit(dummy.Id);
        world.Step();
    }

    [Fact]
    public void Repair_restores_hit_points_at_the_data_rate()
    {
        var world = World();
        var repairer = world.SpawnUnit("EDUOH1", 1, FixVec2.CellCenter(10, 10), stats: Repairer());
        var tank = world.SpawnUnit("EDUHT1", 1, FixVec2.CellCenter(11, 10), stats: Tank());
        world.ScriptSetHp(tank.Id, 500);
        world.Issue(new SetAutoRepairCommand(1, [repairer.Id], false));
        Run(world, 1);
        Assert.Equal(500, tank.Hp); // auto repair off: nothing happens on its own

        world.Issue(new RepairCommand(1, [repairer.Id], tank.Id));
        var log = Run(world, 200);
        // 200 ticks = 50 steps of 5 HP (RepairHPPerTick 5, TicksPerRepair 4): 25 HP per second.
        Assert.Equal(750, tank.Hp);
        Assert.Equal(50, log.OfType<UnitRepaired>().Count(e => e.TargetId == tank.Id));
        Assert.True(world.IsBeingRepaired(tank));

        Run(world, 200);
        Assert.Equal(900, tank.Hp);
        Assert.Equal(UnitOrder.Idle, repairer.Order); // done at full health
        Assert.Equal(0, repairer.RepairTargetId);
    }

    [Fact]
    public void Idle_repairers_repair_own_buildings_nearby_but_never_enemies()
    {
        var world = World();
        var repairer = world.SpawnUnit("UCSUSL1", 1, FixVec2.CellCenter(20, 20), stats: Repairer());
        var building = Centre(world, 1, 24, 20);
        var enemy = world.SpawnUnit("ENEMY", 2, FixVec2.CellCenter(18, 20), stats: Dummy());
        world.ScriptSetHp(building.Id, 2000);
        world.ScriptSetHp(enemy.Id, 1000);
        Run(world, 400);
        Assert.Equal(UnitOrder.Idle, repairer.Order);
        Assert.Equal(2400, building.Hp);
        Assert.Equal(1000, enemy.Hp);

        // Far away (beyond the auto-repair radius): only an explicit order brings it there.
        var far = world.SpawnUnit("FAR", 1, FixVec2.CellCenter(40, 40), stats: Tank());
        world.ScriptSetHp(far.Id, 800);
        Run(world, 40);
        Assert.Equal(800, far.Hp);
        world.Issue(new RepairCommand(1, [repairer.Id], far.Id));
        Run(world, 600);
        Assert.Equal(900, far.Hp);
    }

    [Fact]
    public void Ammunition_stays_empty_without_supply_unless_the_fallback_is_on()
    {
        var world = World();
        var tank = world.SpawnUnit("TANK", 1, FixVec2.CellCenter(10, 10), stats: Tank());
        EmptyMagazines(world, tank);
        var dummy = world.SpawnUnit("DUMMY", 9, FixVec2.CellCenter(12, 10), stats: Dummy());
        var log = Run(world, 1000);
        Assert.Equal(0, tank.Weapons[0].Ammo);
        Assert.DoesNotContain(log, e => e is WeaponFired f && f.UnitId == tank.Id);
        Assert.True(SimWorld.WantsSupply(tank));
        // With nothing left to fire it does not chase an enemy just out of range either.
        world.SpawnUnit("ENEMY", 9, FixVec2.CellCenter(10, 18), stats: Dummy());
        Run(world, 40);
        Assert.Equal(UnitOrder.Idle, tank.Order);

        var old = World();
        old.Combat = old.Combat with { AmmoFallback = true };
        var oldTank = old.SpawnUnit("TANK", 1, FixVec2.CellCenter(10, 10), stats: Tank());
        old.SpawnUnit("DUMMY", 9, FixVec2.CellCenter(12, 10), stats: Dummy());
        var oldLog = Run(old, 700);
        Assert.True(oldLog.OfType<WeaponFired>().Count(e => e.UnitId == oldTank.Id) > 10); // refilled after the 30 s pause
        GC.KeepAlive(dummy);
    }

    [Fact]
    public void Supply_transporter_refills_units_and_reloads_at_its_supply_centre()
    {
        var world = World();
        var centre = Centre(world, 1, 4, 4);
        var tank = world.SpawnUnit("TANK", 1, FixVec2.CellCenter(30, 30), stats: Tank(magazine: 100));
        EmptyMagazines(world, tank);
        var transporter = world.SpawnUnit("EDUAS1", 1, FixVec2.CellCenter(6, 8), stats: Transporter());
        Assert.Equal(500, transporter.SupplyStock); // leaves the factory loaded

        var log = Run(world, 600);
        Assert.Equal(100, tank.Weapons[0].Ammo);
        var delivery = Assert.Single(log.OfType<UnitResupplied>(), e => e.TargetId == tank.Id);
        Assert.Equal(transporter.Id, delivery.SupplierId);
        Assert.Equal(100, delivery.Rounds);

        // Back at the depot it loads up to its AmmoCapacity again.
        Run(world, 600);
        Assert.Equal(500, transporter.SupplyStock);
        Assert.Equal(centre.Id, transporter.SupplyCenterId);
        Assert.Equal(UnitOrder.Idle, transporter.Order);
    }

    [Fact]
    public void Requested_units_are_served_first_and_rounds_cost_their_missile_price()
    {
        var world = World();
        world.SetMoney(1, 1200);
        var near = world.SpawnUnit("NEAR", 1, FixVec2.CellCenter(14, 10), stats: Tank(magazine: 10));
        var far = world.SpawnUnit("FAR", 1, FixVec2.CellCenter(30, 10), stats: Tank(magazine: 2, roundCost: 500));
        EmptyMagazines(world, near);
        EmptyMagazines(world, far);
        world.SetMoney(1, 1200);
        world.Issue(new RequestSupplyCommand(1, [far.Id]));
        var transporter = world.SpawnUnit("EDUAS1", 1, FixVec2.CellCenter(10, 10), stats: Transporter());
        Run(world, 10); // transporters look for work every 10 ticks
        Assert.Equal(far.Id, transporter.SupplyTargetId); // the request beats the nearer unit

        var log = Run(world, 400);
        Assert.Equal(2, far.Weapons[0].Ammo);
        Assert.Equal(200, world.Player(1).Money); // two artillery shells at 500 CR
        Assert.False(far.SupplyRequested);
        Assert.Contains(log, e => e is UnitResupplied { Cost: 1000 });
        Assert.Equal(10, near.Weapons[0].Ammo); // served next
        Assert.Equal(488, transporter.SupplyStock);
    }

    [Fact]
    public void Units_reload_next_to_a_supply_centre_and_aircraft_fly_back_to_one()
    {
        var world = World();
        Centre(world, 1, 20, 20);
        var tank = world.SpawnUnit("TANK", 1, FixVec2.CellCenter(10, 10), stats: Tank(magazine: 50));
        EmptyMagazines(world, tank);
        world.Issue(new SupplyCommand(1, [tank.Id], world.Units.Single(u => u.TypeId == "EDBAB").Id));
        Run(world, 400);
        Assert.Equal(50, tank.Weapons[0].Ammo);
        Assert.Equal(UnitOrder.Idle, tank.Order);

        var bomber = new UnitStats
        {
            MaxHp = 300, Speed = Fix.FromInt(4), Movement = MovementClass.Air,
            Weapons = [new WeaponStats { Id = "BOMB", Range = Fix.FromInt(3), Damage = 1, ShootDelay = 5, MagazineSize = 3, NeedsSupply = true }],
        };
        var plane = world.SpawnUnit("EDUA41", 1, FixVec2.CellCenter(40, 40), stats: bomber);
        EmptyMagazines(world, plane);
        Run(world, 600);
        Assert.Equal(3, plane.Weapons[0].Ammo);
    }

    [Fact]
    public void Lc_regenerators_multiply_the_regeneration_of_units_nearby()
    {
        var world = World();
        var lcUnit = new UnitStats { MaxHp = 600, Speed = Fix.Zero, HpRegeneration = 1 };
        var near = world.SpawnUnit("LCULU1", 1, FixVec2.CellCenter(10, 10), stats: lcUnit);
        var far = world.SpawnUnit("LCULU1", 1, FixVec2.CellCenter(30, 30), stats: lcUnit);
        world.SpawnUnit("LCUOB1", 1, FixVec2.CellCenter(12, 10), stats: new UnitStats { MaxHp = 300, Speed = Fix.Zero, Regenerator = new RegeneratorStats { Multiple = 3, Radius = 4 } });
        world.SpawnUnit("LCUOB1", 1, FixVec2.CellCenter(10, 12), stats: new UnitStats { MaxHp = 300, Speed = Fix.Zero, Regenerator = new RegeneratorStats { Multiple = 2, Radius = 4 } });
        world.ScriptSetHp(near.Id, 100);
        world.ScriptSetHp(far.Id, 100);
        Run(world, 10 * SimWorld.HpRegenTicks);
        Assert.Equal(110, far.Hp); // 1 HP per regeneration step (16 ticks)
        Assert.Equal(130, near.Hp); // the strongest regenerator in reach (x3) counts; they do not stack
    }

    [Fact]
    public void Repair_and_supply_are_deterministic()
    {
        ulong[] Play()
        {
            var world = World();
            world.SetMoney(1, 5000);
            Centre(world, 1, 4, 4);
            var tanks = Enumerable.Range(0, 4).Select(i => world.SpawnUnit("TANK", 1, FixVec2.CellCenter(20 + i, 24), stats: Tank(magazine: 20, roundCost: 3))).ToList();
            foreach (var tank in tanks)
                EmptyMagazines(world, tank);
            world.SpawnUnit("EDUAS1", 1, FixVec2.CellCenter(6, 8), stats: Transporter());
            world.SpawnUnit("EDUAS1", 1, FixVec2.CellCenter(8, 8), stats: Transporter());
            var repairer = world.SpawnUnit("EDUOH1", 1, FixVec2.CellCenter(18, 22), stats: Repairer());
            foreach (var tank in tanks)
                world.ScriptSetHp(tank.Id, 400 + tank.Id);
            world.Issue(new RequestSupplyCommand(1, [tanks[3].Id]));
            var hashes = new ulong[900];
            for (var i = 0; i < hashes.Length; i++)
            {
                if (i == 300)
                    world.Issue(new MoveCommand(1, [repairer.Id], 30, 30));
                world.Step();
                hashes[i] = world.StateHash();
            }

            Assert.All(tanks, t => Assert.Equal(20, t.Weapons[0].Ammo));
            return hashes;
        }

        Assert.Equal(Play(), Play());
    }
}
