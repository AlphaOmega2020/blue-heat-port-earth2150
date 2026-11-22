using System.Text.Json;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;
using Xunit;

namespace Earth2150.Simulation.Tests;

/// <summary>
/// Repair units' take-over, repaint and upgrade, buildings' weapon changes (SimWorld.Refit), and the shipped repairer
/// script's search range (SimWorld.Support), with the rules read from Earth2150.exe (docs/formats/PAR.md).
/// </summary>
public class RefitTests
{
    // ---------------------------------------------------------------- rules

    /// <summary>EDREPAIR1: capabilities 31 (repair, take over units and buildings, repaint), times 50/50/100.</summary>
    private static readonly RepairStats RepTure = new()
    {
        Id = "EDREPAIR1", HpPerStep = 5, ElectronicsPerStep = 5, TicksPerStep = 4, CapturesUnits = true, CapturesBuildings = true, Repaints = true,
        CaptureTicks = 50, RepaintTicks = 50, UpgradeTicks = 100,
    };

    /// <summary>EDREPAIR2: capabilities 63 (adds upgrade), times 25/20/70.</summary>
    private static readonly RepairStats RepTure2 = new()
    {
        Id = "EDREPAIR2", HpPerStep = 10, ElectronicsPerStep = 10, TicksPerStep = 4, CapturesUnits = true, CapturesBuildings = true, Repaints = true,
        Upgrades = true, CaptureTicks = 25, RepaintTicks = 20, UpgradeTicks = 70,
    };

    private static readonly ShieldStats Small = new() { Id = "SMALLGEN", Level = 0, Max = 600, Cost = 100, RequiredResearch = [7] };
    private static readonly ShieldStats Medium = new() { Id = "MEDIUMGEN", Level = 1, Max = 1200, Cost = 250, RequiredResearch = [8] };

    private static UnitStats Repairer(RepairStats repair) => new() { MaxHp = 600, Speed = Fix.FromInt(2), Repair = repair, SightRadius = 10 };

    private static readonly Dictionary<string, PartInfo> Parts = new()
    {
        ["CH1"] = new PartInfo { Id = "CH1", Line = ["CH1", "CH2"], Cost = 300, Slots = [0x800] },
        ["CH2"] = new PartInfo { Id = "CH2", Line = ["CH1", "CH2"], Cost = 300, Slots = [0x800], RequiredResearch = [10] },
        ["W1"] = new PartInfo { Id = "W1", Line = ["W1", "W2"], Cost = 200, BuildTicks = 40, PlugType = 0x830, IsWeapon = true },
        ["W2"] = new PartInfo { Id = "W2", Line = ["W1", "W2"], Cost = 300, BuildTicks = 60, PlugType = 0x830, IsWeapon = true, RequiredResearch = [11] },
        ["X1"] = new PartInfo { Id = "X1", Line = ["X1"], Cost = 500, BuildTicks = 80, PlugType = 0x30, IsWeapon = true },
        ["Y1"] = new PartInfo { Id = "Y1", Line = ["Y1"], Cost = 100, BuildTicks = 20, PlugType = 0x800, IsWeapon = true },
        ["TOWER"] = new PartInfo { Id = "TOWER", Line = ["TOWER"], Cost = 1000, Slots = [0x30], SmallCopula = "COP1", BigCopula = "COP2" },
        ["COP1"] = new PartInfo { Id = "COP1", Line = ["COP1"], PlugType = 0x10 },
        ["COP2"] = new PartInfo { Id = "COP2", Line = ["COP2"], PlugType = 0x20 },
    };

    private static WeaponStats Weapon(string id, int slot) => new()
    {
        Id = id, Slot = slot, Range = Fix.FromInt(5), Damage = id == "W2" ? 60 : 40, ShootDelay = 20, MagazineSize = id == "W2" ? 80 : 50, NeedsSupply = true,
    };

    /// <summary>Stats of the test blueprints: "CH1|CH2 # W..." tanks (600/900 HP) and "TOWER # ..." buildings.</summary>
    private static UnitStats Stats(string blueprint)
    {
        // Repair units and the disabled enemy by their type too, so a restored snapshot gets the same rules.
        if (blueprint.StartsWith("EDUOH1", StringComparison.Ordinal))
            return Repairer(blueprint.Contains("EDREPAIR2") ? RepTure2 : RepTure);
        if (blueprint == "ENEMY")
            return new UnitStats { MaxHp = 500, DisableResist = 200, Speed = Fix.FromInt(2) };
        var parts = BlueprintParts.Parse(blueprint);
        var weapons = new List<WeaponStats>();
        for (var slot = 0; slot < parts.Mounts.Count; slot++)
        {
            foreach (var part in parts.Mounts[slot])
            {
                if (Parts.TryGetValue(part, out var info) && info.IsWeapon)
                    weapons.Add(Weapon(part, slot));
            }
        }

        if (parts.Chassis == "TOWER")
            return new UnitStats { MaxHp = 2000, Speed = Fix.Zero, Structure = new StructureStats(), Weapons = weapons };
        return new UnitStats
        {
            MaxHp = parts.Chassis == "CH2" ? 900 : 600, Speed = Fix.FromInt(2), Weapons = weapons, ShieldOptions = [Small, Medium], Military = weapons.Count > 0,
        };
    }

    private static readonly Dictionary<string, UnitStats> StatsCache = [];

    private static SimWorld World()
    {
        var world = new SimWorld(new NavGrid(48, 48), seed: 31)
        {
            StatsResolver = bp => StatsCache.TryGetValue(bp, out var s) ? s : StatsCache[bp] = Stats(bp),
            PartResolver = id => Parts.GetValueOrDefault(id),
            // Snapshots carry research by name.
            ResearchCatalog = new[] { 7, 8, 10, 11 }.ToDictionary(id => id, id => new Economy.ResearchDef(id, $"RES_{id}", 100, 100, [])),
        };
        return world;
    }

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

    /// <summary>An enemy (player 2) whose electronics two ion hits took to the cap: disabled until a repair unit fixes it.</summary>
    private static Unit DisabledEnemy(SimWorld world, int x, int y, bool recover = false)
    {
        var victim = world.SpawnUnit("ENEMY", 2, FixVec2.CellCenter(x, y),
            stats: new UnitStats { MaxHp = 500, DisableResist = 200, Speed = Fix.FromInt(2), ElectronicsRecover = recover });
        var ion = new WeaponStats { Id = "ION", Range = Fix.FromInt(6), Damage = 100, ShootDelay = 5, Energy = true, Effect = WeaponEffect.Disable };
        var shooter = world.SpawnUnit("IONGUN", 1, FixVec2.CellCenter(x - 3, y), stats: new UnitStats { MaxHp = 100000, Weapons = [ion] });
        for (var i = 0; i < 60 && victim.Electronics < Unit.ElectronicsCap; i++)
            world.Step();
        world.ScriptKillUnit(shooter.Id);
        world.Step();
        Assert.True(victim.IsDisabled);
        return victim;
    }

    // ---------------------------------------------------------------- take-over

    [Fact]
    public void A_repair_unit_takes_over_a_disabled_enemy_after_the_convert_time()
    {
        var world = World();
        var victim = DisabledEnemy(world, 14, 10);
        var repairer = world.SpawnUnit("EDUOH1", 1, FixVec2.CellCenter(15, 10), stats: Repairer(RepTure));
        world.Issue(new SetAutoCaptureCommand(1, [repairer.Id], false));
        world.Issue(new SetAutoRepairCommand(1, [repairer.Id], false));
        Run(world, 30);
        Assert.Equal(2, victim.Owner); // nothing on its own with automatic take-over off

        world.Issue(new CaptureCommand(1, [repairer.Id], victim.Id));
        var log = Run(world, 49);
        Assert.Equal(2, victim.Owner);
        Assert.Equal(RepairOperation.Capture, repairer.RepairOperation);
        log.AddRange(Run(world, 1));
        // ConvertTankTime 50: the target changes owner, its electronics work again, the repair unit is done.
        Assert.Equal(1, victim.Owner);
        Assert.Equal(0, victim.Electronics);
        Assert.False(victim.IsDisabled);
        Assert.Equal(500, victim.Hp);
        Assert.Contains(log, e => e is UnitCaptured { OldOwner: 2, NewOwner: 1 } c && c.TargetId == victim.Id && c.RepairerId == repairer.Id);
        Assert.Equal(UnitOrder.Idle, repairer.Order);
        Assert.Equal(1, world.StatisticsOf(1).UnitsReceived);

        // The new owner commands it.
        world.Issue(new MoveCommand(1, [victim.Id], 30, 30));
        Run(world, 5);
        Assert.Equal(UnitOrder.Move, victim.Order);
    }

    [Fact]
    public void Only_disabled_enemies_and_only_with_the_capability_are_taken_over()
    {
        var world = World();
        var healthy = world.SpawnUnit("ENEMY", 2, FixVec2.CellCenter(20, 10), stats: new UnitStats { MaxHp = 500, Speed = Fix.FromInt(2) });
        var repairer = world.SpawnUnit("EDUOH1", 1, FixVec2.CellCenter(21, 10), stats: Repairer(RepTure));
        Assert.False(world.CanCapture(repairer, healthy)); // not disabled
        world.Issue(new CaptureCommand(1, [repairer.Id], healthy.Id));
        Run(world, 80);
        Assert.Equal(2, healthy.Owner);

        var victim = DisabledEnemy(world, 14, 20);
        var own = world.SpawnUnit("OWN", 1, FixVec2.CellCenter(16, 22), stats: new UnitStats { MaxHp = 500, Speed = Fix.FromInt(2) });
        Assert.True(world.CanCapture(repairer, victim));
        Assert.False(world.CanCapture(repairer, own));
        var plain = world.SpawnUnit("EDUOH1", 1, FixVec2.CellCenter(15, 20), stats: Repairer(new RepairStats { Id = "REPAIR_ONLY" }));
        Assert.False(world.CanCapture(plain, victim)); // capabilities 0x3 only
        world.Issue(new CaptureCommand(1, [plain.Id], victim.Id));
        Run(world, 80);
        Assert.Equal(2, victim.Owner);
    }

    [Fact]
    public void A_take_over_stops_when_the_target_recovers()
    {
        var world = World();
        var victim = world.SpawnUnit("ENEMY", 2, FixVec2.CellCenter(14, 10),
            stats: new UnitStats { MaxHp = 500, DisableResist = 200, Speed = Fix.FromInt(2) });
        var ion = new WeaponStats { Id = "ION", Range = Fix.FromInt(6), Damage = 30, ShootDelay = 100000, Energy = true, Effect = WeaponEffect.Disable };
        var shooter = world.SpawnUnit("IONGUN", 1, FixVec2.CellCenter(11, 10), stats: new UnitStats { MaxHp = 100000, Weapons = [ion] });
        Run(world, 3);
        world.ScriptKillUnit(shooter.Id);
        Assert.True(victim.IsDisabled); // 300 electronics: disabled for about 100 ticks
        var slow = new RepairStats { Id = "SLOW", CapturesUnits = true, CaptureTicks = 400 };
        var repairer = world.SpawnUnit("EDUOH1", 1, FixVec2.CellCenter(15, 10), stats: Repairer(slow));
        world.Issue(new CaptureCommand(1, [repairer.Id], victim.Id));
        Run(world, 300);
        Assert.False(victim.IsDisabled);
        Assert.Equal(2, victim.Owner);
        Assert.Equal(UnitOrder.Idle, repairer.Order);
    }

    [Fact]
    public void Idle_repair_units_take_over_disabled_enemies_in_sight_when_capture_mode_is_on()
    {
        var world = World();
        var victim = DisabledEnemy(world, 14, 10);
        var off = world.SpawnUnit("EDUOH1", 1, FixVec2.CellCenter(20, 10), stats: Repairer(RepTure));
        world.Issue(new SetAutoCaptureCommand(1, [off.Id], false));
        Run(world, 200);
        Assert.Equal(2, victim.Owner);
        Assert.False(off.AutoCapture);

        world.Issue(new SetAutoCaptureCommand(1, [off.Id], true));
        Run(world, 200);
        Assert.Equal(1, victim.Owner);

        // Out of sight (10 cells): left alone.
        var far = DisabledEnemy(world, 40, 40);
        Run(world, 300);
        Assert.Equal(2, far.Owner);
    }

    // ---------------------------------------------------------------- repaint

    [Fact]
    public void Repaint_gives_an_own_unit_the_chosen_side_colour()
    {
        var world = World();
        world.SpawnUnit("THIRD", 3, FixVec2.CellCenter(40, 40), stats: new UnitStats { MaxHp = 100 });
        var repairer = world.SpawnUnit("EDUOH1", 1, FixVec2.CellCenter(10, 10), stats: Repairer(RepTure));
        var tank = world.SpawnUnit("CH1 # W1", 1, FixVec2.CellCenter(11, 10), stats: Stats("CH1 # W1"));
        var enemy = world.SpawnUnit("CH1 # W1", 2, FixVec2.CellCenter(10, 30), stats: Stats("CH1 # W1"));
        Assert.Equal(3, world.MaxSideColor());
        Assert.Equal(2, world.RepaintColorOf(repairer)); // the slot after its owner's (the repairer script's Initialize)
        Assert.False(world.CanRepaint(repairer, enemy));

        world.Issue(new SetRepaintColorCommand(1, [repairer.Id], 3));
        world.Issue(new RepaintCommand(1, [repairer.Id], tank.Id));
        var log = Run(world, 49);
        Assert.Equal(1, tank.ColorOwner);
        log.AddRange(Run(world, 1));
        Assert.Equal(3, tank.SideColor);
        Assert.Equal(3, tank.ColorOwner);
        Assert.Equal(1, tank.Owner); // only the colour changes
        Assert.Contains(log, e => e is UnitRepainted { Color: 3 } r && r.TargetId == tank.Id);
        Assert.Equal(UnitOrder.Idle, repairer.Order);

        // Back to the owner's colour.
        world.Issue(new SetRepaintColorCommand(1, [repairer.Id], 1));
        world.Issue(new RepaintCommand(1, [repairer.Id], tank.Id));
        Run(world, 60);
        Assert.Equal(-1, tank.SideColor);
        Assert.Equal(1, tank.ColorOwner);
    }

    // ---------------------------------------------------------------- upgrade

    private static (SimWorld World, Unit Repairer, Unit Tank) UpgradeScene(int money)
    {
        var world = World();
        var repairer = world.SpawnUnit("EDUOH1 # EDREPAIR2", 1, FixVec2.CellCenter(10, 10), stats: Repairer(RepTure2));
        var tank = world.SpawnUnit("CH1 # W1", 1, FixVec2.CellCenter(11, 10), stats: Stats("CH1 # W1"));
        world.FitShield(tank, Small);
        world.ScriptSetHp(tank.Id, 300);
        world.Issue(new SetAutoRepairCommand(1, [repairer.Id], false));
        world.SetMoney(1, money);
        foreach (var research in new[] { 7, 8, 10, 11 })
            world.GrantResearch(1, research);
        return (world, repairer, tank);
    }

    [Fact]
    public void Upgrade_refits_chassis_shield_and_weapons_after_the_upgrade_time()
    {
        var (world, repairer, tank) = UpgradeScene(1000);
        var steps = world.UpgradeSteps(tank, UpgradeParts.All);
        Assert.Equal([UpgradeParts.Chassis, UpgradeParts.Shield, UpgradeParts.Weapons], steps.Select(s => s.Part));
        Assert.Equal([0, 150, 150], steps.Select(s => s.Cost)); // chassis free, shield the difference, weapon half its price
        Assert.True(world.CanUpgrade(repairer, tank));

        world.Issue(new UpgradeUnitCommand(1, [repairer.Id], tank.Id));
        var log = Run(world, 69);
        Assert.Equal("CH1 # W1", tank.TypeId);
        log.AddRange(Run(world, 1));
        // UpgradeTankTime 70 (UPG1): everything researched is fitted.
        Assert.Equal("CH2 # W2", tank.TypeId);
        Assert.Equal(900, tank.Stats.MaxHp);
        Assert.Equal(450, tank.Hp); // hit points keep their share
        Assert.Equal("MEDIUMGEN", tank.ShieldGenerator?.Id);
        Assert.Equal("W2", tank.Weapons.Single().Stats.Id);
        Assert.Equal(50, tank.Weapons[0].Ammo); // the new weapon takes over the rounds of the one it replaces
        Assert.Equal(700, world.Player(1).Money);
        Assert.Contains(log, e => e is UnitUpgraded { Cost: 300, Parts: UpgradeParts.All } u && u.TargetId == tank.Id && u.RepairerId == repairer.Id);
        Assert.Equal(300, world.StatisticsOf(1).UnitsCost);
        Assert.Equal(UnitOrder.Idle, repairer.Order);
        Assert.False(world.CanUpgrade(repairer, tank)); // nothing better left
    }

    [Fact]
    public void Upgrade_leaves_parts_the_owner_cannot_pay_for_and_tries_again()
    {
        var (world, repairer, tank) = UpgradeScene(100);
        world.Issue(new UpgradeUnitCommand(1, [repairer.Id], tank.Id));
        Run(world, 70);
        Assert.Equal("CH2 # W1", tank.TypeId); // the chassis is free; shield (150) and weapon (150) wait
        Assert.Equal("SMALLGEN", tank.ShieldGenerator?.Id);
        Assert.Equal(100, world.Player(1).Money);
        Assert.Equal(UnitOrder.Repair, repairer.Order); // the repairer script upgrades again while it can

        world.SetMoney(1, 1000);
        Run(world, 70);
        Assert.Equal("CH2 # W2", tank.TypeId);
        Assert.Equal("MEDIUMGEN", tank.ShieldGenerator?.Id);
        Assert.Equal(700, world.Player(1).Money);
    }

    [Fact]
    public void Upgrade_toggles_choose_the_parts_and_only_own_entities_are_upgraded()
    {
        var (world, repairer, tank) = UpgradeScene(1000);
        world.Issue(new SetUpgradePartsCommand(1, [repairer.Id], UpgradeParts.Weapons));
        world.Issue(new UpgradeUnitCommand(1, [repairer.Id], tank.Id));
        Run(world, 70);
        Assert.Equal(UpgradeParts.Weapons, repairer.UpgradeParts);
        Assert.Equal("CH1 # W2", tank.TypeId);
        Assert.Equal("SMALLGEN", tank.ShieldGenerator?.Id);
        Assert.Equal(850, world.Player(1).Money);

        var enemy = world.SpawnUnit("CH1", 2, FixVec2.CellCenter(12, 11), stats: Stats("CH1"));
        world.GrantResearch(2, 10);
        Assert.False(world.CanUpgrade(repairer, enemy));
        var basic = world.SpawnUnit("EDUOH1", 1, FixVec2.CellCenter(9, 9), stats: Repairer(RepTure));
        world.Issue(new SetUpgradePartsCommand(1, [repairer.Id], UpgradeParts.All));
        Run(world, 1);
        Assert.True(world.CanUpgrade(repairer, tank)); // the chassis is left
        Assert.False(world.CanUpgrade(basic, tank)); // capabilities 31: no upgrade
    }

    // ---------------------------------------------------------------- buildings' weapons

    private static (SimWorld World, Unit Tower) Tower(int money)
    {
        var world = World();
        var tower = world.SpawnStructure("TOWER # W1", 1, (20, 20), 0, Stats("TOWER # W1"), [(20, 20)]);
        world.SetMoney(1, money);
        world.GrantResearch(1, 11);
        return (world, tower);
    }

    [Fact]
    public void A_weapon_change_is_built_under_a_copula_for_the_new_weapons_build_time()
    {
        var (world, tower) = Tower(1000);
        world.Issue(new ChangeWeaponCommand(1, tower.Id, 0, "W2"));
        var log = Run(world, 59);
        // A better weapon of the same line costs half its price; the hard point is unarmed under the small copula.
        Assert.Equal(850, world.Player(1).Money);
        Assert.Equal("TOWER # COP1", tower.TypeId);
        Assert.True(tower.IsRefitting);
        Assert.Empty(tower.Weapons);
        Assert.Contains(log, e => e is WeaponChangeStarted { Cost: 150, Ticks: 60 });
        log = Run(world, 1);
        Assert.Equal("TOWER # W2", tower.TypeId);
        Assert.False(tower.IsRefitting);
        Assert.Equal("W2", tower.Weapons.Single().Stats.Id);
        Assert.Contains(log, e => e is UnitUpgraded u && u.TargetId == tower.Id);
        Assert.Equal(150, world.StatisticsOf(1).BuildingsCost);

        // Another line costs the full price.
        world.Issue(new ChangeWeaponCommand(1, tower.Id, 0, "X1"));
        Run(world, 81);
        Assert.Equal("TOWER # X1", tower.TypeId);
        Assert.Equal(350, world.Player(1).Money);
    }

    [Fact]
    public void Weapon_changes_need_a_fitting_researched_weapon_and_the_credits()
    {
        var (world, tower) = Tower(100);
        world.Issue(new ChangeWeaponCommand(1, tower.Id, 0, "X1"));
        var log = Run(world, 2);
        Assert.Contains(log, e => e is CommandRejected { Reason: "not enough credits" });
        Assert.Equal("TOWER # W1", tower.TypeId);
        world.Issue(new ChangeWeaponCommand(1, tower.Id, 0, "Y1")); // plug 0x800 does not fit the 0x30 hard point
        world.Issue(new ChangeWeaponCommand(1, tower.Id, 1, "W2")); // no second hard point
        Run(world, 2);
        Assert.Equal("TOWER # W1", tower.TypeId);
        Assert.Equal(100, world.Player(1).Money);
    }

    [Fact]
    public void Upgrade_all_weapons_refits_a_building_for_half_the_price()
    {
        var (world, tower) = Tower(1000);
        Assert.Equal(150, world.UpgradeSteps(tower, UpgradeParts.Weapons).Single().Cost);
        world.Issue(new UpgradeAllWeaponsCommand(1, tower.Id));
        Run(world, 60);
        Assert.Equal("TOWER # W2", tower.TypeId);
        Assert.Equal(850, world.Player(1).Money);
        Assert.Empty(world.UpgradeSteps(tower, UpgradeParts.Weapons));
    }

    // ---------------------------------------------------------------- search range, saves, determinism

    [Fact]
    public void Idle_repair_units_look_for_damaged_units_within_their_sight()
    {
        var world = World();
        var repairer = world.SpawnUnit("EDUOH1", 1, FixVec2.CellCenter(10, 10), stats: Repairer(RepTure));
        var near = world.SpawnUnit("CH1 # W1", 1, FixVec2.CellCenter(19, 10), stats: Stats("CH1 # W1"));
        var far = world.SpawnUnit("CH1 # W1", 1, FixVec2.CellCenter(10, 22), stats: Stats("CH1 # W1"));
        world.ScriptSetHp(near.Id, 500);
        world.ScriptSetHp(far.Id, 500);
        Run(world, 400);
        // Sight 10: the one 9 cells away is repaired (beyond the old fixed radius of 8), the one 12 cells away is not.
        Assert.Equal(600, near.Hp);
        Assert.Equal(500, far.Hp);
        GC.KeepAlive(repairer);
    }

    [Fact]
    public void A_veteran_repairer_looks_for_damaged_units_within_its_larger_sight()
    {
        // Sight 10, the weapons' level above it 14 (Unit.SightRadius with the experience bonus): an ally 13 cells away is in
        // the veteran's search only.
        var stats = new UnitStats { MaxHp = 600, Speed = Fix.FromInt(2), Repair = RepTure, SightRadius = 10, VeteranSightRadius = 14 };
        var world = World();
        var plain = world.SpawnUnit("EDUOH1", 1, FixVec2.CellCenter(10, 10), stats: stats);
        var promoted = world.SpawnUnit("EDUOH1", 1, FixVec2.CellCenter(10, 30), stats: stats);
        world.SetExperienceLevel(promoted, 4); // +1 sight level
        Assert.Equal(10, plain.SightRadius);
        Assert.Equal(14, promoted.SightRadius);
        var ofPlain = world.SpawnUnit("CH1 # W1", 1, FixVec2.CellCenter(23, 10), stats: Stats("CH1 # W1"));
        var ofPromoted = world.SpawnUnit("CH1 # W1", 1, FixVec2.CellCenter(23, 30), stats: Stats("CH1 # W1"));
        world.ScriptSetHp(ofPlain.Id, 500);
        world.ScriptSetHp(ofPromoted.Id, 500);
        Run(world, 600);
        Assert.Equal(500, ofPlain.Hp);
        Assert.Equal(600, ofPromoted.Hp);
    }

    [Theory]
    [InlineData(false, 1)] // by day it sees the enemy 8 cells away and takes it over
    [InlineData(true, 2)] // at night its vision is 6 cells: the search keeps all 10, but what it finds must be seen by its side
    public void Automatic_capture_skips_a_disabled_enemy_its_side_cannot_see(bool night, int owner)
    {
        var world = World();
        var victim = DisabledEnemy(world, 14, 10);
        world.Rules = PlayRules.NightSight;
        if (night)
            world.ScriptSetTime(0);
        world.SpawnUnit("EDUOH1", 1, FixVec2.CellCenter(22, 10), stats: Repairer(RepTure));
        Run(world, 300);
        Assert.Equal(owner, victim.Owner);
    }

    [Theory]
    [InlineData(false, false, 600)] // by day it sees the neutral vehicle 9 cells away and repairs it
    [InlineData(true, false, 500)] // at night its vision is 6 cells: the search keeps all 10, but what it finds must be seen by its side
    [InlineData(true, true, 600)] // at night beyond its own 6 cells, but inside its 10 and seen by a spotter of its side: repaired
    public void Automatic_repair_skips_a_damaged_neutral_vehicle_its_side_cannot_see(bool night, bool spotter, int hp)
    {
        var world = World();
        world.Rules = PlayRules.NightSight;
        var repairer = world.SpawnUnit("EDUOH1", 1, FixVec2.CellCenter(10, 10), stats: Repairer(RepTure));
        var neutral = world.SpawnUnit("CH1", 2, FixVec2.CellCenter(19, 10), stats: Stats("CH1")); // unarmed
        if (spotter)
            world.SpawnUnit("SPOTTER", 1, FixVec2.CellCenter(19, 13), stats: new UnitStats { MaxHp = 100, SightRadius = 6 }); // under 8 cells: all 6 at night
        world.Issue(new DeclareRelationCommand(1, 2, Scripting.Relation.Neutral));
        world.Issue(new DeclareRelationCommand(2, 1, Scripting.Relation.Neutral));
        world.Step();
        Assert.False(world.AreHostile(1, 2));
        Assert.True(world.CanRepair(repairer, neutral));
        world.ScriptSetHp(neutral.Id, 500);
        if (night)
            world.ScriptSetTime(0);
        Run(world, 400);
        Assert.Equal(!night || spotter, world.IsVisibleTo(1, neutral));
        Assert.Equal(hp, neutral.Hp);
    }

    [Fact]
    public void Refit_state_survives_a_snapshot_and_both_worlds_go_on_alike()
    {
        var (live, tower) = Tower(1000);
        var repairer = live.SpawnUnit("EDUOH1 # EDREPAIR2", 1, FixVec2.CellCenter(10, 10), stats: Repairer(RepTure2));
        var victim = DisabledEnemy(live, 30, 30);
        live.Issue(new SetAutoCaptureCommand(1, [repairer.Id], false));
        live.Issue(new SetUpgradePartsCommand(1, [repairer.Id], UpgradeParts.Weapons | UpgradeParts.Shield));
        live.Issue(new SetRepaintColorCommand(1, [repairer.Id], 2));
        live.Issue(new ChangeWeaponCommand(1, tower.Id, 0, "W2"));
        live.Issue(new CaptureCommand(1, [repairer.Id], victim.Id));
        Run(live, 20);
        Assert.True(tower.IsRefitting);
        Assert.Equal(RepairOperation.Capture, repairer.RepairOperation);

        var json = JsonSerializer.Serialize(live.CaptureSnapshot());
        var restored = World();
        restored.ApplySnapshot(JsonSerializer.Deserialize<WorldSnapshot>(json)!);
        Assert.Equal(live.StateHash(), restored.StateHash());
        var copy = restored.Find(repairer.Id)!;
        Assert.False(copy.AutoCapture);
        Assert.Equal(UpgradeParts.Weapons | UpgradeParts.Shield, copy.UpgradeParts);
        Assert.Equal(2, copy.RepaintColor);
        Assert.Equal(RepairOperation.Capture, copy.RepairOperation);
        Assert.True(restored.Find(tower.Id)!.IsRefitting);

        for (var i = 0; i < 400; i++)
        {
            live.Step();
            restored.Step();
            Assert.True(live.StateHash() == restored.StateHash(), $"diverged at tick {live.Tick}");
        }

        Assert.Equal("TOWER # W2", restored.Find(tower.Id)!.TypeId);
        Assert.Equal(1, restored.Find(victim.Id)!.Owner);
    }
}
