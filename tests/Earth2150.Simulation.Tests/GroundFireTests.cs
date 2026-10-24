using System.Text.Json;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Replay;
using Earth2150.Simulation.Units;
using Xunit;

namespace Earth2150.Simulation.Tests;

/// <summary>Fire at the ground (the original's AttackOnPoint, issue #10): area weapons shell a cell.</summary>
public class GroundFireTests
{
    private static readonly WeaponStats Shell = new()
    {
        Id = "SHELL", Range = Fix.FromInt(12), Damage = 100, ShootDelay = 10, AreaRadius = Fix.FromInt(2), ProjectileSpeed = Fix.FromRatio(1, 2),
    };

    private static readonly WeaponStats Bullet = new() { Id = "BULLET", Range = Fix.FromInt(6), Damage = 30, ShootDelay = 12, ProjectileSpeed = Fix.FromRatio(1, 2) };

    // Short-sighted: it never sees the targets it shells, so only the order makes it fire.
    private static readonly UnitStats Artillery = new() { MaxHp = 300, Weapons = [Shell], SightRadius = 3 };
    private static readonly UnitStats Rifle = new() { MaxHp = 300, Weapons = [Bullet] };
    private static readonly UnitStats Dummy = new() { MaxHp = 100000, Speed = Fix.Zero };

    private static readonly Dictionary<string, UnitStats> Types = new() { ["ART"] = Artillery, ["RIFLE"] = Rifle, ["DUMMY"] = Dummy };

    private static SimWorld NewWorld() => new(new NavGrid(64, 64), seed: 3) { StatsResolver = id => Types.GetValueOrDefault(id) ?? Rifle };

    private static Unit Spawn(SimWorld world, string type, int owner, int x, int y) =>
        world.SpawnUnit(type, owner, FixVec2.CellCenter(x, y), 0, Types[type]);

    [Fact]
    public void Artillery_closes_in_and_shells_the_cell_hurting_only_hostile_units_around_it()
    {
        var world = NewWorld();
        var gun = Spawn(world, "ART", 1, 10, 30);
        var enemy = Spawn(world, "DUMMY", 2, 40, 30);
        var nearEnemy = Spawn(world, "DUMMY", 2, 41, 31); // within the 2 cells of the blast
        var farEnemy = Spawn(world, "DUMMY", 2, 40, 36);
        var friend = Spawn(world, "DUMMY", 1, 39, 30); // own units are not hurt
        world.Issue(new AttackPointCommand(1, [gun.Id], 40, 30));
        world.Step();
        Assert.Equal(UnitOrder.AttackPoint, gun.Order);

        for (var i = 0; i < 900 && enemy.Hp == enemy.Stats.MaxHp; i++)
            world.Step();
        Assert.True(enemy.Hp < enemy.Stats.MaxHp, "the cell was shelled");
        Assert.True((enemy.Position - gun.Position).Length <= Shell.Range + Fix.FromInt(1), "the gun came into range");
        Assert.True(nearEnemy.Hp < nearEnemy.Stats.MaxHp);
        Assert.True(enemy.Hp < nearEnemy.Hp, "damage falls off with the distance from the impact");
        Assert.Equal(farEnemy.Stats.MaxHp, farEnemy.Hp);
        Assert.Equal(friend.Stats.MaxHp, friend.Hp);
    }

    [Fact]
    public void The_cell_is_shelled_into_the_fog_and_until_the_unit_is_stopped()
    {
        var world = NewWorld();
        var gun = Spawn(world, "ART", 1, 10, 30);
        var enemy = Spawn(world, "DUMMY", 2, 20, 30); // 10 cells away: in range but out of sight
        world.Issue(new AttackPointCommand(1, [gun.Id], 21, 30));
        for (var i = 0; i < 200; i++)
            world.Step();
        Assert.True(enemy.Hp < enemy.Stats.MaxHp);
        world.Issue(new StopCommand(1, [gun.Id]));
        for (var i = 0; i < 60; i++)
            world.Step(); // the shells already in the air land
        Assert.Equal(UnitOrder.Idle, gun.Order);
        var hp = enemy.Hp;
        for (var i = 0; i < 200; i++)
            world.Step();
        Assert.Equal(hp, enemy.Hp); // nothing more after the stop
    }

    [Fact]
    public void Units_without_an_area_weapon_ignore_the_order()
    {
        var world = NewWorld();
        var rifle = Spawn(world, "RIFLE", 1, 10, 30);
        var gun = Spawn(world, "ART", 1, 11, 30);
        world.Issue(new MoveCommand(1, [rifle.Id], 20, 30));
        world.Issue(new AttackPointCommand(1, [rifle.Id, gun.Id], 40, 30));
        world.Step();
        Assert.Equal(UnitOrder.Move, rifle.Order); // left with its own order
        Assert.Equal(UnitOrder.AttackPoint, gun.Order);
    }

    [Fact]
    public void A_platoon_ordered_to_shell_acts_on_its_own_and_does_not_look_for_targets()
    {
        var world = NewWorld();
        var units = Enumerable.Range(0, 3).Select(i => Spawn(world, "ART", 1, 10 + i, 30)).ToList();
        world.Issue(new CreatePlatoonCommand(1, units.Select(u => u.Id).ToList()));
        world.Step();
        var platoon = world.Platoons.Single();
        var enemy = Spawn(world, "DUMMY", 2, 40, 30);
        world.Issue(new AttackPointCommand(1, units.Select(u => u.Id).ToList(), 40, 30));
        world.Step();
        Assert.Equal((PlatoonOrder.AttackPoint, (40, 30)), (platoon.Order, platoon.TargetCell));
        Assert.True(platoon.Has(PlatoonFlags.FreeUnits));
        for (var i = 0; i < 1200 && enemy.Hp == enemy.Stats.MaxHp; i++)
            world.Step();
        Assert.True(enemy.Hp < enemy.Stats.MaxHp);
        Assert.Equal(PlatoonEngagement.Idle, platoon.Engagement);
        Assert.All(units, u => Assert.Equal(UnitOrder.AttackPoint, u.Order));
    }

    [Fact]
    public void A_bad_command_changes_nothing_and_the_point_is_cut_to_the_map()
    {
        var world = NewWorld();
        var control = NewWorld();
        var gun = Spawn(world, "ART", 1, 10, 30);
        Spawn(control, "ART", 1, 10, 30);
        world.Issue(new AttackPointCommand(1, null!, 5, 5));
        world.Issue(new AttackPointCommand(2, [gun.Id], 5, 5)); // not theirs
        world.Issue(new AttackPointCommand(1, [999], 5, 5));
        world.Step();
        control.Step();
        Assert.Equal(control.StateHash(), world.StateHash());

        world.Issue(new AttackPointCommand(1, [gun.Id], int.MaxValue, -50, 9));
        world.Step();
        Assert.Equal(((63, 0), 0), (gun.AttackPoint, gun.AttackPointLayer));
    }

    [Fact]
    public void A_battle_with_ground_fire_replays_and_restores_to_the_same_hashes()
    {
        static SimWorld Build()
        {
            var world = NewWorld();
            Spawn(world, "ART", 1, 10, 30);
            Spawn(world, "ART", 1, 11, 31);
            Spawn(world, "DUMMY", 2, 38, 30);
            Spawn(world, "DUMMY", 2, 39, 32);
            return world;
        }

        var live = Build();
        var replayed = Build();
        var command = new AttackPointCommand(1, [1, 2], 38, 31);
        var json = CommandCodec.ToJson(command);
        Assert.Equal(json, CommandCodec.ToJson(CommandCodec.FromJson(json)));
        live.Issue(command);
        replayed.Issue(CommandCodec.FromJson(json));
        for (var i = 0; i < 300; i++)
        {
            live.Step();
            replayed.Step();
            Assert.True(live.StateHash() == replayed.StateHash(), $"replay diverged at tick {i}");
        }

        // Carried in the middle of the shelling (shells in the air) and restored.
        var snapshot = JsonSerializer.Serialize(live.CaptureSnapshot());
        var restored = NewWorld();
        restored.ApplySnapshot(JsonSerializer.Deserialize<WorldSnapshot>(snapshot)!);
        Assert.Equal(live.StateHash(), restored.StateHash());
        Assert.Equal(snapshot, JsonSerializer.Serialize(restored.CaptureSnapshot()));
        for (var i = 0; i < 300; i++)
        {
            live.Step();
            restored.Step();
            Assert.True(live.StateHash() == restored.StateHash(), $"restored world diverged at tick {live.Tick}");
        }

        Assert.Contains(live.Units, u => u.Owner == 2 && u.Hp < u.Stats.MaxHp);
    }
}
