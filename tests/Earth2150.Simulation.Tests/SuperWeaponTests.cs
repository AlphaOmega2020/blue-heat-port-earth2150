using Earth2150.Simulation.Combat;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;
using Xunit;

namespace Earth2150.Simulation.Tests;

/// <summary>
/// The mass-destruction line and the weather (SimWorld.SuperWeapons, SimWorld.Weather): silos loaded by supply, the
/// control centres' firing order, charge and recharge times, damage and area of the impact, SDI interception, the weather
/// control centre's orders and their effects on play, determinism and snapshots.
/// </summary>
public class SuperWeaponTests
{
    private const int NukeResearch = 211;

    private static readonly SuperMissileStats Nuke = new()
    {
        Id = "MIS_HR4", Damage = 5000, AreaRadius = Fix.FromInt(7), Speed = Fix.FromRatio(32, 64), RawSpeed = 32, Interceptable = true, ShieldPiercing = true,
        Cost = 5000, PlusRange = 45,
    };

    private static readonly SuperMissileStats Plasma = new()
    {
        Id = "MIS_PCP", Damage = 2000, AreaRadius = Fix.FromInt(5), Speed = Fix.FromRatio(45, 64), RawSpeed = 45, Energy = true, PlusRange = 45,
    };

    private static readonly UnitStats Bbc = new()
    {
        MaxHp = 3000, Cost = 1500, BuildTicks = 100, Speed = Fix.Zero,
        Structure = new StructureStats { AddOn = "SILO", MaxAddOns = 4, Super = new SuperWeaponStats { Kind = SuperWeaponKind.MissileControl } },
    };

    private static readonly UnitStats Silo = new()
    {
        MaxHp = 2400, Cost = 1500, BuildTicks = 50, Speed = Fix.Zero,
        Structure = new StructureStats { IsAddOn = true, Super = new SuperWeaponStats { Kind = SuperWeaponKind.Silo, Missile = Nuke, Range = 300 } },
        Weapons =
        [
            new WeaponStats
            {
                Id = "MIS_HR4", Range = Fix.FromInt(300), Damage = 5000, Manual = true, NeedsSupply = true, MagazineSize = 1, RoundCost = 5000,
                RoundResearch = [NukeResearch], ShootDelay = 1,
            },
        ],
    };

    private static readonly UnitStats PlasmaControl = new()
    {
        MaxHp = 2400, Cost = 1500, BuildTicks = 100, Speed = Fix.Zero,
        Structure = new StructureStats { AddOn = "CANNON", MaxAddOns = 4, Super = new SuperWeaponStats { Kind = SuperWeaponKind.PlasmaControl } },
    };

    private static readonly UnitStats PlasmaCannon = new()
    {
        MaxHp = 600, Cost = 1500, BuildTicks = 50, Speed = Fix.Zero,
        Structure = new StructureStats
        {
            IsAddOn = true, Super = new SuperWeaponStats { Kind = SuperWeaponKind.PlasmaCannon, Missile = Plasma, Range = 300, ReloadTicks = 4000 },
        },
    };

    private static readonly UnitStats WeatherCentre = new()
    {
        MaxHp = 1500, Cost = 1500, BuildTicks = 100, Speed = Fix.Zero,
        Structure = new StructureStats { Super = new SuperWeaponStats { Kind = SuperWeaponKind.WeatherControl } },
    };

    private static readonly UnitStats SdiTower = new()
    {
        MaxHp = 1500, Speed = Fix.Zero, Structure = new StructureStats(),
        Weapons =
        [
            new WeaponStats
            {
                Id = "LCCSD", Range = Fix.FromInt(10), Damage = 40, ShootDelay = 20, MagazineSize = 1, ReloadDelay = 10, Regenerates = true,
                AntiMissile = true, CanTargetAir = true,
            },
        ],
    };

    private static readonly UnitStats Target = new() { MaxHp = 10_000, Speed = Fix.Zero };
    private static readonly UnitStats Tank = new() { MaxHp = 1000, Speed = Fix.FromInt(2) };

    private static readonly UnitStats SolarCell = new()
    {
        MaxHp = 600, Cost = 100, BuildTicks = 10, Speed = Fix.Zero, Structure = new StructureStats { PowerProduced = 100, Solar = true },
    };

    private static UnitStats Transporter() => new()
    {
        MaxHp = 900, Speed = Fix.FromInt(4), Movement = MovementClass.Air, Supply = new SupplyStats { Capacity = 60, PutTicks = 16, LoadTicks = 16 },
    };

    private static readonly WeatherRules Weather = new()
    {
        Lightning = Enumerable.Range(0, 5).Select(i => new SuperMissileStats { Id = $"LIGHTNING{i + 1}", Damage = new[] { 800, 1200, 1500, 2000, 3000 }[i], Energy = true })
            .ToList(),
        Meteors = Enumerable.Range(0, 5).Select(i => new SuperMissileStats
        {
            Id = $"METEOR{i + 1}", Damage = new[] { 800, 1200, 1500, 2000, 3000 }[i], AreaRadius = Fix.FromInt(2 + i),
            Speed = Fix.FromRatio(110 + 10 * i, 64), ShieldPiercing = true,
        }).ToList(),
    };

    private static SimWorld World(int season = 3, ulong seed = 9)
    {
        var world = new SimWorld(new NavGrid(160, 160), seed)
        {
            StatsResolver = blueprint => blueprint switch
            {
                "BBC" => Bbc,
                "SILO" => Silo,
                "PLASMA" => PlasmaControl,
                "CANNON" => PlasmaCannon,
                "WEATHER" => WeatherCentre,
                "T" => Target,
                "CELL" => SolarCell,
                _ => Tank,
            },
            WeatherRules = Weather,
            Season = season,
        };
        world.SetMoney(1, 50_000);
        world.SetMoney(2, 50_000);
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

    private static List<(int X, int Y)> Square(int x, int y, int size) =>
        Enumerable.Range(0, size * size).Select(i => (x + i % size, y + i / size)).ToList();

    private static Unit Spawn(SimWorld world, string type, UnitStats stats, int x, int y, int size, int owner = 1) =>
        world.SpawnStructure(type, owner, (x, y), 0, stats, Square(x, y, size));

    /// <summary>A missile control centre with one silo attached (built through the add-on command), loaded and armed.</summary>
    private static (Unit Bbc, Unit Silo) LoadedSilo(SimWorld world)
    {
        var bbc = Spawn(world, "BBC", Bbc, 20, 20, 3);
        world.Issue(new AddOnCommand(1, bbc.Id, 23, 20, 0));
        Run(world, 60);
        var silo = world.Units.Single(u => u.TypeId == "SILO");
        Assert.Equal(bbc.Id, silo.AddOnOf);
        Assert.False(silo.UnderConstruction);
        Assert.Equal(SuperPhase.Empty, world.SuperStateOf(silo)!.Phase);
        Assert.Equal(0, silo.Weapons[0].Ammo); // a new silo is empty: the missile comes by supply
        return (bbc, silo);
    }

    private static void Arm(SimWorld world, Unit silo)
    {
        world.ScriptSetAmmo(silo.Id, 100);
        Run(world, 1);
        Assert.Equal(SuperPhase.Arming, world.SuperStateOf(silo)!.Phase);
        Run(world, SimWorld.SiloArmTicks);
        Assert.Equal(SuperPhase.Ready, world.SuperStateOf(silo)!.Phase);
    }

    [Fact]
    public void Silos_attach_to_their_control_centre_and_are_loaded_by_supply_once_the_missile_is_researched()
    {
        var world = World();
        var (_, silo) = LoadedSilo(world);
        var centre = world.SpawnStructure("EDBAB", 1, (30, 20), 0,
            new UnitStats { MaxHp = 2400, Speed = Fix.Zero, Structure = new StructureStats { Role = StructureRole.SupplyCenter } }, Square(30, 20, 2));
        var transporter = world.SpawnUnit("EDUAS1", 1, FixVec2.CellCenter(32, 22), stats: Transporter());
        var money = world.Player(1).Money;

        // Without RES_ED_MHR4 the missile is out of reach: nobody brings one.
        Run(world, 400);
        Assert.Equal(0, silo.Weapons[0].Ammo);
        Assert.Equal(money, world.Player(1).Money);

        world.GrantResearch(1, NukeResearch);
        var log = Run(world, 1200);
        Assert.Equal(1, silo.Weapons[0].Ammo);
        Assert.Equal(money - 5000, world.Player(1).Money); // one ballistic missile: its price
        Assert.Contains(log, e => e is UnitResupplied r && r.TargetId == silo.Id && r.Cost == 5000);
        // Delivered: 90 ticks of arming, then ready.
        Assert.Equal(SuperPhase.Ready, world.SuperStateOf(silo)!.Phase);
        Assert.NotNull(centre);
        Assert.NotNull(transporter);
    }

    [Fact]
    public void A_fired_missile_flies_at_its_speed_and_hits_everyone_in_its_area_by_distance()
    {
        var world = World();
        var (bbc, silo) = LoadedSilo(world);
        Arm(world, silo);
        var enemyAtCentre = world.SpawnUnit("T", 2, FixVec2.CellCenter(100, 100), stats: Target);
        var enemyAt3 = world.SpawnUnit("T", 2, FixVec2.CellCenter(103, 100), stats: Target);
        var ownAt5 = world.SpawnUnit("T", 1, FixVec2.CellCenter(100, 105), stats: Target);
        var outside = world.SpawnUnit("T", 2, FixVec2.CellCenter(108, 100), stats: Target);

        world.Issue(new SuperWeaponFireCommand(1, bbc.Id, 100, 100));
        var log = Run(world, 1 + SimWorld.SuperLaunchTicks);
        var launch = Assert.Single(log.OfType<SuperWeaponLaunched>());
        Assert.Equal(SuperPhase.Closing, world.SuperStateOf(silo)!.Phase);
        Assert.Equal(silo.Id, launch.BuildingId);
        Assert.Equal(0, silo.Weapons[0].Ammo);
        var missile = Assert.Single(world.SuperMissiles);
        // Straight up 16 cells, a hidden wait at Speed 32 / 256 cells a tick over the ground, then the dive at about 62°
        // onto the aim (Earth2150.exe 0x4A2B90, 0x4A08A0).
        var path = Assert.IsType<BallisticPath>(missile.Path);
        Assert.Equal(path.Duration, missile.Duration);
        Assert.Equal(silo.Position, path.Top);
        Assert.Equal(path.FromHeight + BallisticPath.ClimbHeight, path.TopHeight);
        Assert.True(path.WaitTicks > 0);
        Assert.True(path.IsHidden(path.ClimbTicks + 1));
        Assert.True(path.IsDiving(path.ClimbTicks + path.WaitTicks + 1));

        log = Run(world, missile.Duration + 1);
        Assert.Single(log.OfType<SuperMissileImpact>());
        Assert.Equal(10_000 - 5000, enemyAtCentre.Hp); // full damage at the impact point
        Assert.Equal(10_000 - 5000 * 4 / 7, enemyAt3.Hp); // × (R − d) / R
        Assert.Equal(10_000 - 5000 * 2 / 7, ownAt5.Hp); // the owner's own units too
        Assert.Equal(10_000, outside.Hp);
        Assert.Equal(SuperPhase.Empty, world.SuperStateOf(silo)!.Phase); // closed (40 + 20 ticks), empty until the next delivery
    }

    [Fact]
    public void A_shot_ordered_while_the_silo_is_empty_waits_for_the_missile()
    {
        var world = World();
        var (bbc, silo) = LoadedSilo(world);
        world.Issue(new SuperWeaponFireCommand(1, bbc.Id, 90, 90));
        Run(world, 200);
        Assert.Empty(world.SuperMissiles);
        Assert.Equal((90, 90), world.SuperStateOf(silo)!.Target);
        Arm(world, silo);
        var log = Run(world, SimWorld.SuperLaunchTicks + 2);
        Assert.Single(log.OfType<SuperWeaponLaunched>());
    }

    [Fact]
    public void Plasma_cannons_recharge_for_their_reload_time_and_the_centre_fires_them_in_turn()
    {
        var world = World();
        var control = Spawn(world, "PLASMA", PlasmaControl, 40, 40, 3);
        world.Issue(new AddOnCommand(1, control.Id, 43, 40, 0));
        world.Issue(new AddOnCommand(1, control.Id, 43, 41, 0));
        Run(world, 52); // built (50 ticks of self-assembly)
        var cannons = world.Units.Where(u => u.TypeId == "CANNON").OrderBy(u => u.Id).ToList();
        Assert.Equal(2, cannons.Count);
        Assert.All(cannons, c => Assert.False(c.UnderConstruction));
        Assert.All(cannons, c => Assert.Equal(SuperPhase.Recharging, world.SuperStateOf(c)!.Phase));
        Assert.Equal((0, 2), world.SuperReadiness(control));

        Run(world, 4000);
        Assert.All(cannons, c => Assert.Equal(SuperPhase.Ready, world.SuperStateOf(c)!.Phase));
        Assert.Equal((2, 2), world.SuperReadiness(control));

        world.Issue(new SuperWeaponFireCommand(1, control.Id, 120, 120));
        world.Issue(new SuperWeaponFireCommand(1, control.Id, 125, 125));
        var log = Run(world, SimWorld.SuperLaunchTicks + 2);
        var launches = log.OfType<SuperWeaponLaunched>().ToList();
        Assert.Equal(2, launches.Count);
        Assert.Equal(cannons.Select(c => c.Id).Order(), launches.Select(l => l.BuildingId).Order()); // one shot each

        // 4000 ticks of recharge after the closing animation, then ready again.
        Run(world, SimWorld.SuperCloseTicks + 3990);
        Assert.All(cannons, c => Assert.Equal(SuperPhase.Recharging, world.SuperStateOf(c)!.Phase));
        Run(world, 20);
        Assert.All(cannons, c => Assert.Equal(SuperPhase.Ready, world.SuperStateOf(c)!.Phase));
    }

    [Fact]
    public void A_centre_given_to_another_player_keeps_its_cannons_and_their_charge()
    {
        // !354: GiveAllBuildingsTo hands player 6's charged plasma control to the player, who has three seconds to fire.
        var world = World();
        var control = Spawn(world, "PLASMA", PlasmaControl, 40, 40, 3, owner: 2);
        world.Issue(new AddOnCommand(2, control.Id, 43, 40, 0));
        world.Issue(new AddOnCommand(2, control.Id, 43, 41, 0));
        Run(world, 4060);
        Assert.Equal((2, 2), world.SuperReadiness(control));

        // Re-created with new ids, centre first (id order, as GiveAllBuildingsTo does).
        foreach (var building in world.Units.Where(u => u.IsAlive && u.Owner == 2).OrderBy(u => u.Id).ToList())
            world.ScriptTransferUnit(building.Id, 1);
        var mine = world.Units.Single(u => u.IsAlive && u.TypeId == "PLASMA");
        var cannons = world.Units.Where(u => u.IsAlive && u.TypeId == "CANNON").ToList();
        Assert.NotEqual(control.Id, mine.Id);
        Assert.Equal(1, mine.Owner);
        Assert.All(cannons, c => Assert.Equal((1, mine.Id), (c.Owner, c.AddOnOf)));
        Assert.All(cannons, c => Assert.Equal(SuperPhase.Ready, world.SuperStateOf(c)!.Phase));
        Assert.Equal((2, 2), world.SuperReadiness(mine));

        world.Issue(new SuperWeaponFireCommand(1, mine.Id, 120, 120));
        world.Issue(new SuperWeaponFireCommand(1, mine.Id, 120, 120));
        var log = Run(world, SimWorld.SuperLaunchTicks + 2);
        Assert.Equal(cannons.Select(c => c.Id).Order(), log.OfType<SuperWeaponLaunched>().Select(l => l.BuildingId).Order());

        // The script takes the centre back: the cannons stay with the player but cannot fire without it.
        world.ScriptTransferUnit(mine.Id, 2);
        Assert.Equal("no control centre", world.SuperFireProblem(cannons[0], 120, 120));
    }

    [Fact]
    public void Plasma_blasts_are_energy_damage_through_armour_into_shields_first()
    {
        var world = World();
        var control = Spawn(world, "PLASMA", PlasmaControl, 40, 40, 3);
        world.Issue(new AddOnCommand(1, control.Id, 43, 40, 0));
        Run(world, 4060);
        var armoured = world.SpawnUnit("T", 2, FixVec2.CellCenter(80, 80), stats: new UnitStats { MaxHp = 5000, Armor = 75, Speed = Fix.Zero });
        world.Issue(new SuperWeaponFireCommand(1, control.Id, 80, 80));
        Run(world, 800);
        Assert.Equal(5000 - 2000, armoured.Hp); // energy damage ignores armour (TypeOfDamage 5)
    }

    [Fact]
    public void Sdi_lasers_shoot_down_ballistic_missiles_in_reach_but_never_units()
    {
        var world = World();
        var (bbc, silo) = LoadedSilo(world);
        Arm(world, silo);
        var sdi = world.SpawnStructure("LCBSD", 2, (100, 98), 0, SdiTower, Square(100, 98, 2));
        var enemy = world.SpawnUnit("T", 2, FixVec2.CellCenter(100, 100), stats: Target);
        var tank = world.SpawnUnit("TANK", 1, FixVec2.CellCenter(102, 98), stats: Tank);

        world.Issue(new SuperWeaponFireCommand(1, bbc.Id, 100, 100));
        var log = Run(world, 1600);
        var interception = Assert.Single(log.OfType<MissileIntercepted>());
        Assert.Equal(sdi.Id, interception.ShooterId);
        Assert.Empty(log.OfType<SuperMissileImpact>());
        Assert.Empty(world.SuperMissiles);
        Assert.Equal(10_000, enemy.Hp);
        Assert.Equal(1000, tank.Hp); // the SDI laser never fired at the enemy tank next to it
        // Shot down on its way down, within the laser's reach (10 cells in space).
        Assert.True(interception.Height < Fix.FromInt(10));
    }

    [Fact]
    public void Anti_missile_weapons_shoot_down_rockets_of_ordinary_weapons_too()
    {
        var world = World();
        var rockets = new UnitStats
        {
            MaxHp = 1000, Speed = Fix.Zero,
            Weapons =
            [
                new WeaponStats
                {
                    Id = "ROCKETS", Range = Fix.FromInt(9), Damage = 40, ShootDelay = 30, MagazineSize = 100, ReloadDelay = 600,
                    ProjectileSpeed = Fix.FromRatio(40, 64), Interceptable = true,
                },
            ],
        };
        var launcher = world.SpawnUnit("ROCKETS", 1, FixVec2.CellCenter(50, 50), stats: rockets);
        var target = world.SpawnUnit("T", 2, FixVec2.CellCenter(58, 50), stats: Target);
        world.SpawnStructure("LCBSD", 2, (59, 52), 0, SdiTower, Square(59, 52, 2));
        var log = Run(world, 400);
        var shots = log.OfType<WeaponFired>().Count(f => f.UnitId == launcher.Id);
        var intercepted = log.OfType<MissileIntercepted>().Count();
        Assert.True(shots >= 10, $"{shots} shots");
        // One SDI laser every 20 ticks against a rocket every 30: about two in three shot down.
        Assert.InRange(intercepted, shots / 2, shots);
        Assert.InRange(target.Hp, 10_000 - 40 * (shots - intercepted) - 40, 10_000 - 40 * (shots - intercepted) + 40); // (one may be in flight)
    }

    [Fact]
    public void Firing_needs_the_add_on_attached_and_the_target_in_reach()
    {
        var world = World();
        var (bbc, silo) = LoadedSilo(world);
        Assert.Null(world.SuperFireProblem(bbc, 150, 150));
        Assert.Equal("outside the map", world.SuperFireProblem(bbc, 500, 10));
        var lone = Spawn(world, "SILO", Silo, 60, 60, 1);
        Run(world, 1);
        Assert.Equal("no control centre", world.SuperFireProblem(lone, 10, 10));
        world.Issue(new SuperWeaponFireCommand(2, bbc.Id, 50, 50)); // not the owner
        world.Issue(new SuperWeaponFireCommand(1, lone.Id, 50, 50));
        Run(world, 5);
        Assert.Null(world.SuperStateOf(silo)!.Target);
        Assert.Null(world.SuperStateOf(lone)!.Target);
    }

    [Fact]
    public void Weather_control_charges_half_for_rain_and_full_for_storms_and_follows_the_season()
    {
        var world = World(season: 3);
        var centre = Spawn(world, "WEATHER", WeatherCentre, 10, 10, 3);
        Run(world, SimWorld.WeatherHalfCharge - 1);
        Assert.Equal("not charged", world.WeatherProblem(centre, WeatherOrder.Rain, 60, 60));
        Run(world, 2);
        Assert.Null(world.WeatherProblem(centre, WeatherOrder.Rain, 60, 60));
        Assert.Equal("not charged", world.WeatherProblem(centre, WeatherOrder.RainStorm, 60, 60));
        Assert.Equal("not in this climate", world.WeatherProblem(centre, WeatherOrder.Snow, 60, 60));
        Assert.Equal("not in this climate", world.WeatherProblem(centre, WeatherOrder.MeteorRain, 60, 60));

        world.Issue(new WeatherControlCommand(1, centre.Id, WeatherOrder.Rain, 60, 60));
        var log = Run(world, SimWorld.WeatherExecuteTicks + 2);
        Assert.Single(log.OfType<WeatherMade>());
        Assert.Equal(0, world.WeatherCharge(centre) / 10); // all the charge is used
        var front = Assert.Single(world.WeatherFronts);
        Assert.Equal(WeatherKind.Rain, front.Kind);
        Assert.Equal((300, 2000, 300, 10), (front.Up, front.Const, front.Down, front.Intensity));

        Run(world, SimWorld.WeatherFullCharge);
        Assert.Null(world.WeatherProblem(centre, WeatherOrder.RainStorm, 60, 60));
        Assert.Equal(SimWorld.WeatherFullCharge, world.WeatherCharge(centre));
    }

    [Fact]
    public void A_thunderstorm_strikes_lightning_that_damages_what_stands_there()
    {
        var world = World(season: 2);
        world.ScriptStorm(80, 80, 30, 300, 1200, 300, 10, 2, 5);
        var units = new List<Unit>();
        for (var x = 60; x <= 100; x += 2)
        {
            for (var y = 60; y <= 100; y += 2)
                units.Add(world.SpawnUnit("T", 2, FixVec2.CellCenter(x, y), stats: Target));
        }

        var log = Run(world, 1800);
        var strikes = log.OfType<LightningStruck>().ToList();
        // d = 400 / (30 × 2) = 6: a strike every 3..8 ticks while the storm holds (fewer while it rises and falls).
        Assert.InRange(strikes.Count, 180, 330);
        Assert.All(strikes, s => Assert.StartsWith("LIGHTNING", s.MissileType));
        // Power 5: mostly the weakest bolt (800), a few stronger ones.
        Assert.True(strikes.Count(s => s.MissileType == "LIGHTNING1") > strikes.Count * 6 / 10);
        Assert.Contains(units, u => u.Hp < 10_000);
        Assert.Empty(world.WeatherFronts);
    }

    [Fact]
    public void A_meteor_shower_drops_meteors_that_hit_an_area()
    {
        var world = World(season: 5);
        var centre = Spawn(world, "WEATHER", WeatherCentre, 10, 10, 3);
        Run(world, SimWorld.WeatherFullCharge + 1);
        var targets = Enumerable.Range(0, 25).Select(i => world.SpawnUnit("T", 2, FixVec2.CellCenter(70 + i % 5 * 4, 70 + i / 5 * 4), stats: Target)).ToList();
        world.Issue(new WeatherControlCommand(1, centre.Id, WeatherOrder.MeteorRain, 78, 78));
        var log = Run(world, 1900);
        var impacts = log.OfType<SuperMissileImpact>().ToList();
        // d = 500 / (30 × 2) = 8: a meteor every 4..11 ticks while it holds.
        Assert.InRange(impacts.Count, 130, 260);
        Assert.Equal(impacts.Count, log.OfType<SuperWeaponLaunched>().Count());
        Assert.True(targets.Count(t => t.Hp < 10_000) >= 10);
    }

    [Fact]
    public void Snow_takes_a_sight_level_and_clouds_dim_solar_cells()
    {
        var world = World(season: 0);
        var cell = Spawn(world, "CELL", SolarCell, 40, 40, 1);
        var scout = world.SpawnUnit("T", 1, FixVec2.CellCenter(42, 42), stats: new UnitStats { MaxHp = 100, SightRadius = 16 });
        Run(world, 2);
        Assert.Equal(100, world.Player(1).PowerProduced);
        Assert.Equal(16, world.SightNow(scout, 16));

        world.ScriptPrecipitation(snow: true, 40, 40, 30, 20, 400, 20, 10);
        Run(world, 40);
        Assert.Equal(255, world.CloudDensity(40, 40));
        Assert.True(world.IsSnowingAt(42, 42));
        Assert.Equal(12, world.SightNow(scout, 16)); // one sight level (4 cells) less
        Assert.Equal(4, world.SightNow(scout, 4)); // never below one level
        Assert.Equal(6, world.SightNow(scout, 6)); // one level and 2 cells: the level stays, so do the cells
        // Night takes a level more (0x40ED90: at night, then in snow, each only while the level is above 1).
        Assert.Equal(8, world.SightNow(scout, 16, night: true));
        Assert.Equal(4, world.SightNow(scout, 12, night: true));
        Assert.Equal(4, world.SightNow(scout, 8, night: true));
        Assert.Equal(6, world.SightNow(scout, 10, night: true)); // an aircraft at level 2 keeps its 2 extra cells
        Assert.Equal(40, world.Player(1).PowerProduced); // 40 % + 60 % × (255 − 255) / 255
        Assert.Equal(40, world.PowerOutput(cell));

        Run(world, 500);
        Assert.Empty(world.WeatherFronts);
        Assert.Equal(0, world.CloudDensity(40, 40));
        Assert.Equal(100, world.Player(1).PowerProduced);
    }

    [Fact]
    public void Clear_sky_removes_the_clouds_and_wind_blows_them_away()
    {
        var world = World(season: 3);
        var centre = Spawn(world, "WEATHER", WeatherCentre, 10, 10, 3);
        world.ScriptPrecipitation(snow: false, 80, 80, 20, 20, 30_000, 20, 10);
        Run(world, SimWorld.WeatherFullCharge + 1);
        Assert.True(world.IsRainingAt(80, 80));
        Assert.Equal("no clouds there", world.WeatherProblem(centre, WeatherOrder.ClearSky, 140, 140));
        world.Issue(new WeatherControlCommand(1, centre.Id, WeatherOrder.ClearSky, 82, 81));
        Run(world, SimWorld.WeatherExecuteTicks + 2);
        Assert.Empty(world.WeatherFronts);
        Assert.Equal(0, world.CloudDensity(80, 80));

        // Wind towards the east (64): the next cloud drifts east, a block per 1024 × 4 / 10 ticks.
        world.ScriptPrecipitation(snow: false, 80, 80, 20, 20, 5000, 20, 10);
        world.ScriptWind(1, 3000, 1, 10, 64);
        Run(world, 2100);
        var cloud = world.WeatherFronts.Single(f => f.Kind == WeatherKind.Rain);
        Assert.InRange(cloud.X, 96, 104);
        Assert.Equal(80, cloud.Y);
    }

    [Fact]
    public void Super_weapons_and_weather_are_deterministic_and_survive_a_snapshot()
    {
        static (SimWorld World, Unit Bbc) Scene()
        {
            var world = World(season: 2, seed: 31);
            var bbc = Spawn(world, "BBC", Bbc, 20, 20, 3);
            world.Issue(new AddOnCommand(1, bbc.Id, 23, 20, 0));
            for (var i = 0; i < 70; i++)
                world.Step();
            var silo = world.Units.Single(u => u.TypeId == "SILO");
            world.ScriptSetAmmo(silo.Id, 100);
            for (var i = 0; i < 100; i++)
                world.Step();
            for (var i = 0; i < 12; i++)
                world.SpawnUnit("T", 2, FixVec2.CellCenter(90 + i * 2, 100), stats: Target);
            world.ScriptStorm(100, 100, 25, 50, 800, 50, 10, 3, 7);
            world.Issue(new SuperWeaponFireCommand(1, bbc.Id, 100, 100));
            return (world, bbc);
        }

        var (a, _) = Scene();
        var (b, _) = Scene();
        for (var i = 0; i < 150; i++)
        {
            a.Step();
            b.Step();
            Assert.Equal(a.StateHash(), b.StateHash());
        }

        // Mid-flight and mid-storm: a restored world goes on exactly like the original.
        Assert.NotEmpty(a.SuperMissiles);
        var snapshot = a.CaptureSnapshot();
        var json = System.Text.Json.JsonSerializer.Serialize(snapshot);
        var c = new SimWorld(new NavGrid(160, 160), 31) { StatsResolver = a.StatsResolver, WeatherRules = Weather };
        c.ApplySnapshot(System.Text.Json.JsonSerializer.Deserialize<WorldSnapshot>(json)!);
        Assert.Equal(json, System.Text.Json.JsonSerializer.Serialize(c.CaptureSnapshot()));
        Assert.Equal(a.StateHash(), c.StateHash());
        for (var i = 0; i < 700; i++)
        {
            a.Step();
            c.Step();
            Assert.Equal(a.StateHash(), c.StateHash());
        }
    }
}
