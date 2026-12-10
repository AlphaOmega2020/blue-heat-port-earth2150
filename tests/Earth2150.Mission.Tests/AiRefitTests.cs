using Earth2150.AI;
using Earth2150.Simulation;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;
using Xunit;

namespace Earth2150.Mission.Tests;

/// <summary>
/// The computer player's refitting (game/src/AI/AiRefit.cs, linked): aiUpgradeCannons re-arms its buildings with better
/// researched weapons, its repair units leave take-overs alone (the AI repairer script), and a disabled unit gets the
/// nearest repair unit that is idle or on a less urgent repair.
/// </summary>
public class AiRefitTests
{
    private static readonly Dictionary<string, PartInfo> Parts = new()
    {
        ["TOWER"] = new PartInfo { Id = "TOWER", Line = ["TOWER"], Slots = [0x30], SmallCopula = "COP1" },
        ["COP1"] = new PartInfo { Id = "COP1", Line = ["COP1"], PlugType = 0x10 },
        ["GUN1"] = new PartInfo { Id = "GUN1", Line = ["GUN1", "GUN2"], Cost = 200, BuildTicks = 40, PlugType = 0x30, IsWeapon = true },
        ["GUN2"] = new PartInfo { Id = "GUN2", Line = ["GUN1", "GUN2"], Cost = 400, BuildTicks = 50, PlugType = 0x30, IsWeapon = true, RequiredResearch = [5] },
    };

    private static UnitStats Stats(string blueprint)
    {
        if (blueprint == "REPAIRER")
            return new UnitStats { MaxHp = 600, Speed = Fix.FromInt(2), Repair = new RepairStats { Id = "EDREPAIR1", CapturesUnits = true } };
        if (blueprint == "TANK")
            return new UnitStats { MaxHp = 500, DisableResist = 200, Speed = Fix.FromInt(2) };
        var parts = BlueprintParts.Parse(blueprint);
        var weapons = parts.Mounts.SelectMany((m, slot) => m.Where(p => p.StartsWith("GUN")).Select(p => new WeaponStats
        {
            Id = p, Slot = slot, Range = Fix.FromInt(6), Damage = 10,
        })).ToList();
        return new UnitStats { MaxHp = 2000, Speed = Fix.Zero, Structure = new StructureStats(), Weapons = weapons };
    }

    private static SimWorld World() => new(new NavGrid(64, 64), seed: 7)
    {
        StatsResolver = Stats,
        PartResolver = id => Parts.GetValueOrDefault(id),
    };

    [Fact]
    public void Upgrade_cannons_refits_buildings_with_researched_weapons_while_affordable()
    {
        var world = World();
        var first = world.SpawnStructure("TOWER # GUN1", 1, (10, 10), 0, Stats("TOWER # GUN1"), [(10, 10)]);
        var second = world.SpawnStructure("TOWER # GUN1", 1, (20, 10), 0, Stats("TOWER # GUN1"), [(20, 10)]);
        world.SpawnStructure("TOWER # GUN1", 2, (40, 40), 0, Stats("TOWER # GUN1"), [(40, 40)]);
        world.SetMoney(1, 10000);
        Assert.Empty(AiRefit.BuildingRefits(world, 1, 10000)); // nothing better researched yet

        world.GrantResearch(1, 5);
        // Half of GUN2's price per building; the budget covers one of the two.
        var refits = AiRefit.BuildingRefits(world, 1, 300).ToList();
        Assert.Equal([first.Id], refits.Select(r => r.Command.StructureId));
        Assert.Equal(200, refits[0].Cost);

        foreach (var refit in AiRefit.BuildingRefits(world, 1, 10000).ToList())
            world.Issue(refit.Command);
        for (var i = 0; i < 60; i++)
            world.Step();
        Assert.Equal("TOWER # GUN2", first.TypeId);
        Assert.Equal("TOWER # GUN2", second.TypeId);
        Assert.Equal(9600, world.Player(1).Money);
        Assert.Empty(AiRefit.BuildingRefits(world, 1, 10000));
    }

    [Fact]
    public void Computer_repair_units_take_nothing_over_and_go_to_disabled_units_first()
    {
        var world = World();
        var near = world.SpawnUnit("REPAIRER", 1, FixVec2.CellCenter(10, 10), stats: Stats("REPAIRER"));
        var far = world.SpawnUnit("REPAIRER", 1, FixVec2.CellCenter(45, 10), stats: Stats("REPAIRER"));
        var seen = new HashSet<int>();
        Assert.Equal([near.Id, far.Id], AiRefit.RepairersToSetUp(world, 1, seen));
        Assert.Empty(AiRefit.RepairersToSetUp(world, 1, seen)); // once per unit
        world.Issue(new SetAutoCaptureCommand(1, [near.Id, far.Id], false));
        world.Step();
        Assert.False(near.AutoCapture);

        // A tank knocked out by ion fire 15 cells away: the nearer repair unit goes there.
        var tank = world.SpawnUnit("TANK", 1, FixVec2.CellCenter(25, 10), stats: Stats("TANK"));
        var ion = new WeaponStats { Id = "ION", Range = Fix.FromInt(6), Damage = 100, ShootDelay = 5, Energy = true, Effect = WeaponEffect.Disable };
        var shooter = world.SpawnUnit("ION", 2, FixVec2.CellCenter(25, 14), stats: new UnitStats { MaxHp = 100000, Weapons = [ion] });
        for (var i = 0; i < 40 && tank.Electronics < Unit.ElectronicsCap; i++)
            world.Step();
        world.ScriptKillUnit(shooter.Id);
        world.Step();
        Assert.True(tank.ElectronicsDestroyed);

        var orders = AiRefit.Rescues(world, 1);
        var order = Assert.Single(orders);
        Assert.Equal([near.Id], order.UnitIds);
        Assert.Equal(tank.Id, order.TargetUnitId);
        world.Issue(order);
        for (var i = 0; i < 1200 && tank.IsDisabled; i++)
            world.Step();
        Assert.False(tank.IsDisabled);
        Assert.Empty(AiRefit.Rescues(world, 1));
    }
}
