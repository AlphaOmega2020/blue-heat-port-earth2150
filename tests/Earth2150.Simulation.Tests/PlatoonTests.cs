using System.Text.Json;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Replay;
using Earth2150.Simulation.Units;
using Xunit;

namespace Earth2150.Simulation.Tests;

/// <summary>Platoons (issue #10): the group model in the simulation core. Rules: docs/formats/ECO.md, "Platoons in the engine".</summary>
public class PlatoonTests
{
    private static readonly WeaponStats Gun = new()
    {
        Id = "TESTGUN", Range = Fix.FromInt(6), Damage = 30, ShootDelay = 12, ProjectileSpeed = Fix.FromRatio(1, 2),
    };

    private static readonly UnitStats Tank = new() { MaxHp = 300, Cost = 400, Weapons = [Gun] };
    private static readonly UnitStats Helicopter = new() { MaxHp = 200, Weapons = [Gun], Movement = MovementClass.Air };
    private static readonly UnitStats Harvester = new() { MaxHp = 200, Harvest = new HarvestStats { Mode = HarvestMode.Dig } };
    private static readonly UnitStats Barracks = new() { MaxHp = 1000, Speed = Fix.Zero, Structure = new StructureStats() };

    /// <summary>
    /// Two small armies on an open map (identical for every call). Player 1's tanks have the odd ids 1, 3, 5, 7, 9, 11 at the
    /// cells (6,10) (7,10) (8,10) (6,12) (7,12) (8,12); player 2's have the even ids.
    /// </summary>
    private static SimWorld NewWorld()
    {
        var world = new SimWorld(new NavGrid(48, 48), seed: 2150) { StatsResolver = _ => Tank };
        for (var i = 0; i < 6; i++)
        {
            world.SpawnUnit("TANK", 1, FixVec2.CellCenter(6 + i % 3, 10 + i / 3 * 2), 0, Tank);
            world.SpawnUnit("TANK", 2, FixVec2.CellCenter(36 + i % 3, 10 + i / 3 * 2), 32768, Tank);
        }

        return world;
    }

    private static Unit Spawn(SimWorld world, int owner, int x, int y, UnitStats stats) =>
        world.SpawnUnit("X", owner, FixVec2.CellCenter(x, y), 0, stats);

    private static Platoon Create(SimWorld world, int player, params int[] ids)
    {
        var before = world.Platoons.Count;
        world.Issue(new CreatePlatoonCommand(player, ids));
        world.Step();
        Assert.Equal(before + 1, world.Platoons.Count);
        return world.Platoons.Last();
    }

    private static (int, int, int)[] Layout(Platoon platoon) => platoon.Members.Select(m => (m.UnitId, m.Dx, m.Dy)).ToArray();

    /// <summary>What must always hold: the leader at (0, 0), no unit twice, and units and platoons agree on who belongs where.</summary>
    private static void AssertConsistent(SimWorld world)
    {
        var seen = new HashSet<int>();
        foreach (var platoon in world.Platoons)
        {
            Assert.NotEmpty(platoon.Members);
            Assert.Equal((0, 0), (platoon.Members[0].Dx, platoon.Members[0].Dy));
            foreach (var member in platoon.Members)
            {
                Assert.True(seen.Add(member.UnitId), $"unit {member.UnitId} twice");
                var unit = world.Find(member.UnitId);
                Assert.NotNull(unit);
                Assert.Equal(platoon.Id, unit.PlatoonId);
                Assert.Equal(platoon.Owner, unit.Owner);
            }
        }

        foreach (var unit in world.Units.Where(u => u.PlatoonId != 0))
            Assert.Contains(unit.Id, world.FindPlatoon(unit.PlatoonId)!.Members.Select(m => m.UnitId));
    }

    private static void Run(SimWorld world, int ticks)
    {
        for (var i = 0; i < ticks; i++)
        {
            world.Step();
            AssertConsistent(world);
        }
    }

    [Fact]
    public void Looking_a_platoon_up_allocates_nothing_and_the_list_is_in_id_order()
    {
        // Members look their platoon up every tick (SimWorld.PlatoonCombat) and the HUD every frame.
        var world = NewWorld();
        var platoons = new List<Platoon>();
        for (var i = 0; i < 5; i++)
            platoons.Add(Create(world, 1, Spawn(world, 1, 5 + i * 3, 5, Tank).Id, Spawn(world, 1, 6 + i * 3, 5, Tank).Id));
        world.Issue(new DisposePlatoonCommand(1, platoons[1].Id));
        world.Step();
        Assert.Equal(platoons.Where((_, i) => i != 1).Select(p => p.Id), world.Platoons.Select(p => p.Id));

        var leader = platoons[3].LeaderId;
        var found = 0;
        for (var i = 0; i < 5; i++)
            found += world.FindPlatoon(platoons[2].Id) != null && world.PlatoonOf(leader) != null ? 1 : 0;
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 1000; i++)
            found += world.FindPlatoon(platoons[2].Id) != null && world.PlatoonOf(leader) != null ? 1 : 0;
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
        Assert.Equal(1005, found);
    }

    // ---------------------------------------------------------------- saves must not change

    /// <summary>
    /// Guards the saves: a game that never creates a platoon must hash exactly as it did before platoons existed, tick for
    /// tick, or every old save and replay (command logs checked against hashes) stops loading.
    /// </summary>
    [Fact]
    public void A_game_without_platoons_hashes_as_before()
    {
        var world = NewWorld();
        var mine = world.Units.Where(u => u.Owner == 1).Select(u => u.Id).ToList();
        var theirs = world.Units.Where(u => u.Owner == 2).Select(u => u.Id).ToList();
        world.Issue(new MoveCommand(1, mine, 20, 14));
        world.Issue(new AttackMoveCommand(2, theirs, 24, 14));
        for (var i = 0; i < 300; i++)
            world.Step();

        // What the code gives (without platoons) for this game. Recorded again with the cell-by-cell movement (issue #36, which
        // broke compatibility on purpose; before that main gave 2362041349430163714) and with the weapons' pace and the air's
        // heat (issue #89: the aim is part of the state; before that 10118704468458375266), and the season (issue #89: it sets the
        // units' base laser heat, so it is part of the state too), and with the original's movement segments (starts, arcs and
        // stops, whose start and length are hashed with the step; before that 11295354443137659667), and with their whole-tick times,
        // turn segments and entry places (2565133358688186475 before).
        Assert.Equal(11221795692443929806UL, world.StateHash());
        var json = JsonSerializer.Serialize(world.CaptureSnapshot());
        Assert.DoesNotContain("Platoons", json);
        Assert.DoesNotContain("NextPlatoonId", json);
    }

    [Fact]
    public void Making_a_platoon_and_changing_it_changes_the_hash()
    {
        var world = NewWorld();
        var control = NewWorld();
        control.Step();
        world.Step();
        Assert.Equal(control.StateHash(), world.StateHash());

        var platoon = Create(world, 1, 1, 3, 7);
        Create(control, 1, 1, 3, 7);
        Assert.Equal(control.StateHash(), world.StateHash());
        control.Step();
        world.Step();
        Assert.NotEqual(NewWorld().StateHash(), world.StateHash());

        world.Issue(new RotatePlatoonCommand(1, platoon.Id, 64));
        world.Step();
        control.Step();
        Assert.NotEqual(control.StateHash(), world.StateHash()); // only the offsets differ
    }

    // ---------------------------------------------------------------- layouts

    [Theory]
    [InlineData(1, "0,0")]
    [InlineData(2, "0,0 1,0")]
    [InlineData(6, "0,0 1,0 -1,0 2,0 -2,0 3,0")]
    [InlineData(7, "0,0 1,0 -1,0 2,0 -2,0 3,0 -3,0")]
    public void Line_puts_the_others_alternately_right_and_left_of_the_leader(int count, string expected) =>
        Assert.Equal(expected, string.Join(' ', Enumerable.Range(0, count).Select(i => Platoon.Slot(PlatoonFormation.Line, i, count)).Select(s => $"{s.Dx},{s.Dy}")));

    [Theory]
    [InlineData(1, "0,0")]
    [InlineData(2, "0,0 1,0")]
    [InlineData(4, "0,0 1,0 0,1 1,1")]
    [InlineData(5, "0,0 1,0 2,0 0,1 1,1")]
    [InlineData(10, "0,0 1,0 2,0 3,0 0,1 1,1 2,1 3,1 0,2 1,2")]
    public void Square_has_the_smallest_side_that_holds_everyone_and_the_leader_in_a_corner(int count, string expected) =>
        Assert.Equal(expected, string.Join(' ', Enumerable.Range(0, count).Select(i => Platoon.Slot(PlatoonFormation.Square, i, count)).Select(s => $"{s.Dx},{s.Dy}")));

    [Fact]
    public void Columns4_is_the_computer_players_layout()
    {
        Assert.Equal((3, 0), Platoon.Slot(PlatoonFormation.Columns4, 3, 9));
        Assert.Equal((0, 1), Platoon.Slot(PlatoonFormation.Columns4, 4, 9));
        Assert.Equal((0, 2), Platoon.Slot(PlatoonFormation.Columns4, 8, 9));
    }

    [Fact]
    public void The_form_commands_lay_the_platoon_out_and_free_the_units()
    {
        var world = NewWorld();
        var platoon = Create(world, 1, 1, 3, 5, 7, 9, 11);
        world.Issue(new AttackCommand(1, [1, 3, 5, 7, 9, 11], 2));
        world.Step();
        Assert.True(platoon.Has(PlatoonFlags.FreeUnits));

        world.Issue(new SetPlatoonFormationCommand(1, platoon.Id, PlatoonFormation.Line));
        world.Step();
        Assert.Equal([(1, 0, 0), (3, 1, 0), (5, -1, 0), (7, 2, 0), (9, -2, 0), (11, 3, 0)], Layout(platoon));
        Assert.False(platoon.Has(PlatoonFlags.FreeUnits));

        world.Issue(new SetPlatoonFormationCommand(1, platoon.Id, PlatoonFormation.Square));
        world.Step();
        Assert.Equal([(1, 0, 0), (3, 1, 0), (5, 2, 0), (7, 0, 1), (9, 1, 1), (11, 2, 1)], Layout(platoon));
        AssertConsistent(world);
    }

    [Fact]
    public void Turn_follows_the_originals_rules()
    {
        var world = NewWorld();
        var platoon = Create(world, 1, 1, 3, 7); // 3 is one cell right of the leader, 7 two cells below it
        Assert.Equal([(1, 0, 0), (3, 1, 0), (7, 0, 2)], Layout(platoon));

        (int, int, int)[] After(int angle)
        {
            world.Issue(new RotatePlatoonCommand(1, platoon.Id, angle));
            world.Step();
            return Layout(platoon);
        }

        Assert.Equal([(1, 0, 0), (3, 0, -1), (7, 2, 0)], After(64)); // right: (dx, dy) -> (dy, -dx)
        Assert.Equal([(1, 0, 0), (3, 1, 0), (7, 0, 2)], After(-64)); // left undoes it
        Assert.Equal([(1, 0, 0), (3, -1, 0), (7, 0, 2)], After(128)); // a mirror of dx, not a half turn
        After(128);
        Assert.Equal([(1, 0, 0), (3, 1, 0), (7, 0, 2)], Layout(platoon));
        foreach (var nothing in new[] { 0, 32, 96, 160, 224, int.MinValue })
            Assert.Equal([(1, 0, 0), (3, 1, 0), (7, 0, 2)], After(nothing));
        Assert.Equal([(1, 0, 0), (3, 0, -1), (7, 2, 0)], After(0x140)); // only angle & 0xE0 counts
        After(-64);
        for (var i = 0; i < 4; i++)
            After(64);
        Assert.Equal([(1, 0, 0), (3, 1, 0), (7, 0, 2)], Layout(platoon));
    }

    // ---------------------------------------------------------------- forming

    [Fact]
    public void A_new_platoon_keeps_the_shape_the_units_stood_in_and_the_first_id_leads()
    {
        var world = NewWorld();
        var platoon = Create(world, 1, 5, 1, 3); // 5 is at (8,10), 1 at (6,10), 3 at (7,10)
        Assert.Equal(5, platoon.LeaderId);
        Assert.Equal([(5, 0, 0), (1, -2, 0), (3, -1, 0)], Layout(platoon));
        Assert.Equal(PlatoonKind.Ground, platoon.Kind);
        Assert.True(platoon.Has(PlatoonFlags.KeepFormation));
        Assert.False(platoon.Has(PlatoonFlags.HqDefense)); // "Normal"
        Assert.Equal(PlatoonMovementMode.HoldPosition, platoon.MovementMode);
        Assert.All(new[] { 1, 3, 5 }, id => Assert.Equal(platoon.Id, world.Find(id)!.PlatoonId));
        Assert.Contains(world.Events, e => e is PlatoonCreated { Kind: PlatoonKind.Ground, Owner: 1 });
        AssertConsistent(world);
    }

    [Fact]
    public void Only_living_combat_units_of_the_leaders_kind_and_owner_join_and_each_once()
    {
        var world = NewWorld();
        var building = world.SpawnUnit("X", 1, FixVec2.CellCenter(20, 20), 0, Barracks);
        var harvester = Spawn(world, 1, 21, 20, Harvester);
        var helicopter = Spawn(world, 1, 22, 20, Helicopter);
        var corpse = Spawn(world, 1, 23, 20, Tank);
        world.ScriptKillUnit(corpse.Id);
        var platoon = Create(world, 1, 999, building.Id, harvester.Id, 2, corpse.Id, 3, helicopter.Id, 3, 1);
        Assert.Equal([3, 1], platoon.Members.Select(m => m.UnitId).ToArray()); // enemy 2, unknown 999, the rest not eligible, 3 only once
        Assert.Equal(PlatoonKind.Ground, platoon.Kind);

        var air = Create(world, 1, helicopter.Id);
        Assert.Equal(PlatoonKind.Air, air.Kind);
    }

    [Fact]
    public void A_command_with_nobody_eligible_makes_nothing_and_uses_no_id()
    {
        var world = NewWorld();
        var control = NewWorld();
        world.Issue(new CreatePlatoonCommand(1, [2, 4, 999]));
        world.Issue(new CreatePlatoonCommand(1, []));
        world.Step();
        control.Step();
        Assert.Empty(world.Platoons);
        Assert.DoesNotContain(world.Events, e => e is PlatoonCreated);
        Assert.Equal(control.StateHash(), world.StateHash());
        Assert.Equal(1, Create(world, 1, 1).Id);
    }

    [Fact]
    public void Adding_and_removing_members()
    {
        var world = NewWorld();
        var platoon = Create(world, 1, 1, 3);
        var heli = Spawn(world, 1, 9, 9, Helicopter);
        world.Issue(new AddToPlatoonCommand(1, platoon.Id, [7, heli.Id, 2, 7]));
        world.Step();
        Assert.Equal([(1, 0, 0), (3, 1, 0), (7, 0, 2)], Layout(platoon)); // not the helicopter, not the enemy, 7 once

        world.Issue(new RemoveFromPlatoonCommand(1, [3, 2, 999]));
        world.Step();
        Assert.Equal([1, 7], platoon.Members.Select(m => m.UnitId).ToArray());
        Assert.Equal(0, world.Find(3)!.PlatoonId);

        world.Issue(new RemoveFromPlatoonCommand(1, [1, 7]));
        world.Step();
        Assert.Empty(world.Platoons);
        Assert.Contains(world.Events, e => e is PlatoonDisbanded { Emptied: true });
        AssertConsistent(world);
    }

    [Fact]
    public void Disposing_a_platoon_leaves_the_units_with_their_orders()
    {
        var world = NewWorld();
        var platoon = Create(world, 1, 1, 3, 7);
        world.Issue(new MoveCommand(1, [1, 3, 7], 30, 30));
        world.Step();
        Assert.All(new[] { 1, 3, 7 }, id => Assert.Equal(UnitOrder.Move, world.Find(id)!.Order));

        world.Issue(new DisposePlatoonCommand(2, platoon.Id)); // not theirs
        world.Step();
        Assert.Single(world.Platoons);
        world.Issue(new DisposePlatoonCommand(1, platoon.Id));
        world.Step();
        Assert.Empty(world.Platoons);
        Assert.Contains(world.Events, e => e is PlatoonDisbanded { Emptied: false });
        Assert.All(new[] { 1, 3, 7 }, id => Assert.Equal((UnitOrder.Move, 0), (world.Find(id)!.Order, world.Find(id)!.PlatoonId)));
    }

    [Fact]
    public void Banners_are_the_least_used_and_numbers_the_lowest_free()
    {
        var world = NewWorld();
        var made = new[] { 1, 3, 5, 7, 9 }.Select(id => Create(world, 1, id)).ToList();
        Assert.Equal([1, 2, 3, 4, 5], made.Select(p => p.Banner).ToArray());
        Assert.All(made, p => Assert.Equal(1, p.Number));

        var sixth = Create(world, 1, 11);
        Assert.Equal((1, 2), (sixth.Banner, sixth.Number));

        var other = Create(world, 2, 2); // another owner counts on its own
        Assert.Equal((1, 1), (other.Banner, other.Number));

        world.Issue(new DisposePlatoonCommand(1, made[2].Id)); // banner 3 is free again
        world.Step();
        var again = Create(world, 1, Spawn(world, 1, 15, 15, Tank).Id);
        Assert.Equal((3, 1), (again.Banner, again.Number));
    }

    [Fact]
    public void A_platoon_made_empty_by_taking_over_its_units_passes_on_its_banner_and_number()
    {
        var world = NewWorld();
        var a = Create(world, 1, 1);
        var b = Create(world, 1, 3);
        Assert.Equal((1, 2), (a.Banner, b.Banner));

        world.Issue(new CreatePlatoonCommand(1, [3, 5])); // takes 3 out of b: b is gone, the new one carries its banner
        world.Step();
        var merged = world.Platoons.Last();
        Assert.Equal(2, world.Platoons.Count);
        Assert.DoesNotContain(world.Platoons, p => p.Id == b.Id);
        Assert.Equal((2, 1), (merged.Banner, merged.Number));
        Assert.DoesNotContain(world.Events, e => e is PlatoonDisbanded or PlatoonLost); // the merge is silent
        AssertConsistent(world);
    }

    // ---------------------------------------------------------------- losses

    [Fact]
    public void When_the_leader_is_destroyed_the_next_member_leads_and_the_shape_stays()
    {
        var world = NewWorld();
        var platoon = Create(world, 1, 1, 3, 7);
        world.ScriptKillUnit(1);
        world.Step();
        Assert.Equal(3, platoon.LeaderId);
        Assert.Equal([(3, 0, 0), (7, -1, 2)], Layout(platoon)); // 7 was one cell left of and two below 3 all along
        Assert.DoesNotContain(world.Events, e => e is PlatoonLost);
        Assert.Contains(world.Events, e => e is UnitDestroyed { UnitId: 1 });
        AssertConsistent(world);

        world.ScriptKillUnit(7);
        world.Step();
        Assert.Equal([(3, 0, 0)], Layout(platoon));
    }

    [Fact]
    public void The_last_member_destroyed_loses_the_platoon()
    {
        var world = NewWorld();
        var platoon = Create(world, 1, 1, 3);
        world.ScriptKillUnit(3);
        world.ScriptKillUnit(1);
        world.Step();
        Assert.Empty(world.Platoons);
        Assert.Single(world.Events, e => e is PlatoonLost { Owner: 1 } lost && lost.PlatoonId == platoon.Id);
        var gone = world.Events.OfType<PlatoonLost>().Single();
        Assert.Equal((platoon.Banner, platoon.Number, 3), (gone.Banner, gone.Number, gone.LastUnitId)); // the last unit to go
        Assert.Equal(FixVec2.CellCenter(7, 10), gone.At);
        AssertConsistent(world);
    }

    [Fact]
    public void Units_removed_or_given_away_drop_out_of_their_platoon()
    {
        var world = NewWorld();
        var platoon = Create(world, 1, 1, 3, 5, 7);
        world.ScriptRemoveUnit(5);
        var given = world.ScriptTransferUnit(3, 2)!;
        Assert.Equal([1, 7], platoon.Members.Select(m => m.UnitId).ToArray());
        Assert.Equal(0, given.PlatoonId);
        world.ScriptRemoveUnit(1);
        Assert.Equal(7, platoon.LeaderId);
        AssertConsistent(world);
    }

    // ---------------------------------------------------------------- orders

    [Fact]
    public void An_order_naming_every_member_is_noted_on_the_platoon_and_marches_it()
    {
        var withPlatoon = NewWorld();
        var plain = NewWorld();
        var platoon = Create(withPlatoon, 1, 1, 3, 7);
        plain.Step();

        withPlatoon.Issue(new MoveCommand(1, [7, 3, 1], 30, 31));
        plain.Issue(new MoveCommand(1, [7, 3, 1], 30, 31));
        withPlatoon.Step();
        plain.Step();
        Assert.Equal((PlatoonOrder.Move, (30, 31)), (platoon.Order, platoon.TargetCell));
        Assert.False(platoon.Has(PlatoonFlags.FreeUnits));

        for (var i = 0; i < 100; i++)
        {
            withPlatoon.Step();
            plain.Step();
        }

        // The platoon marches as a group (PlatoonMovementTests); loose units are not touched by it.
        Assert.Equal(PlatoonMotion.Moving, platoon.Motion);

        withPlatoon.Issue(new AttackCommand(1, [1, 3, 7], 2));
        withPlatoon.Step();
        Assert.Equal((PlatoonOrder.Attack, 2), (platoon.Order, platoon.TargetUnitId));
        Assert.True(platoon.Has(PlatoonFlags.FreeUnits));
        withPlatoon.Issue(new StopCommand(1, [1, 3, 7]));
        withPlatoon.Step();
        Assert.Equal(PlatoonOrder.None, platoon.Order);
        Assert.False(platoon.Has(PlatoonFlags.FreeUnits));
    }

    [Fact]
    public void An_order_naming_only_some_members_leaves_the_platoon_alone()
    {
        var world = NewWorld();
        var platoon = Create(world, 1, 1, 3, 7);
        var before = world.StateHash();
        world.Issue(new MoveCommand(1, [1, 3], 30, 31));
        world.Issue(new AttackCommand(1, [1, 3, 5], 2));
        world.Step();
        Assert.Equal(PlatoonOrder.None, platoon.Order);
        Assert.False(platoon.Has(PlatoonFlags.FreeUnits));
        Assert.NotEqual(before, world.StateHash()); // the units did move
    }

    [Fact]
    public void Aircraft_platoons_move_with_free_units_and_the_rest_settings_stick()
    {
        var world = NewWorld();
        var a = Spawn(world, 1, 15, 15, Helicopter);
        var b = Spawn(world, 1, 16, 15, Helicopter);
        var air = Create(world, 1, a.Id, b.Id);
        world.Issue(new MoveCommand(1, [a.Id, b.Id], 30, 30));
        world.Step();
        Assert.True(air.Has(PlatoonFlags.FreeUnits));

        world.Issue(new SetPlatoonTypeCommand(1, air.Id, Defensive: true));
        world.Issue(new SetPlatoonMovementModeCommand(1, air.Id, PlatoonMovementMode.FollowEnemy));
        world.Issue(new SetPlatoonLightsCommand(1, air.Id, PlatoonLights.Off));
        world.Step();
        Assert.True(air.Has(PlatoonFlags.HqDefense));
        Assert.Equal((PlatoonMovementMode.FollowEnemy, PlatoonLights.Off), (air.MovementMode, air.Lights));
        world.Issue(new SetPlatoonTypeCommand(1, air.Id, Defensive: false));
        world.Step();
        Assert.False(air.Has(PlatoonFlags.HqDefense));
    }

    // ---------------------------------------------------------------- bad input

    [Fact]
    public void Bad_platoon_commands_are_ignored_without_a_trace()
    {
        var world = NewWorld();
        var control = NewWorld();
        var platoon = Create(world, 1, 1, 3, 7);
        Create(control, 1, 1, 3, 7);

        Command[] bad =
        [
            new CreatePlatoonCommand(1, null!), new AddToPlatoonCommand(1, platoon.Id, null!), new RemoveFromPlatoonCommand(1, null!),
            new AddToPlatoonCommand(1, 0, [5]), new AddToPlatoonCommand(1, -4, [5]), new AddToPlatoonCommand(1, 99999, [5]),
            new AddToPlatoonCommand(2, platoon.Id, [2]), new DisposePlatoonCommand(1, 0), new DisposePlatoonCommand(1, 99999),
            new DisposePlatoonCommand(2, platoon.Id), new RotatePlatoonCommand(2, platoon.Id, 64), new RotatePlatoonCommand(1, 77, 64),
            new SetPlatoonFormationCommand(1, platoon.Id, (PlatoonFormation)99), new SetPlatoonFormationCommand(1, platoon.Id, (PlatoonFormation)(-1)),
            new SetPlatoonMovementModeCommand(1, platoon.Id, (PlatoonMovementMode)7), new SetPlatoonLightsCommand(1, platoon.Id, (PlatoonLights)(-3)),
            new SetPlatoonTypeCommand(2, platoon.Id, true), new MoveCommand(1, null!, 3, 3), new StopCommand(1, null!),
            new AttackCommand(1, null!, 2), new AttackMoveCommand(1, null!, 3, 3), new RemoveFromPlatoonCommand(7, [1, 3]),
            new SetPlatoonWallsCommand(2, platoon.Id, true), new SetPlatoonWallsCommand(1, 99999, true), new SetPlatoonWallsCommand(1, 0, false),
            new SetPlatoonLightsCommand(2, platoon.Id, PlatoonLights.On), new SetPlatoonLightsCommand(1, 99999, PlatoonLights.Off),
            new FireAtPointCommand(1, null!, 5, 5), new HoldPositionCommand(1, null!), new PatrolCommand(1, null!, 5, 5), new EscortCommand(1, null!, 2),
        ];
        foreach (var command in bad)
            world.Issue(command);
        world.Step();
        control.Step();
        Assert.Equal(control.StateHash(), world.StateHash());
        Assert.DoesNotContain(world.Events, e => e is PlatoonCreated or PlatoonDisbanded or PlatoonLost);
        AssertConsistent(world);
    }

    [Fact]
    public void A_unit_that_changes_hands_leaves_its_platoon()
    {
        var world = NewWorld();
        var platoon = Create(world, 1, 1, 3, 7);
        var id = platoon.Id;
        var unit = world.Find(3)!;
        world.Capture(unit, 2);
        world.Step();
        Assert.Equal(0, unit.PlatoonId);
        Assert.DoesNotContain(world.FindPlatoon(id)!.Members, m => m.UnitId == 3);
        AssertConsistent(world);

        // The last member of a platoon going: the platoon ends (disbanded, not lost).
        world.Capture(world.Find(1)!, 2);
        world.Capture(world.Find(7)!, 2);
        Assert.Null(world.FindPlatoon(id));
        Assert.Contains(world.Events, e => e is PlatoonDisbanded { PlatoonId: var p, Emptied: true } && p == id);
        world.Step();
        AssertConsistent(world);
    }

    [Fact]
    public void Orders_of_the_unit_scripts_set_the_named_members_apart_even_when_the_whole_platoon_is_named()
    {
        foreach (var make in new Func<IReadOnlyList<int>, Command>[]
                 {
                     ids => new HoldPositionCommand(1, ids), ids => new PatrolCommand(1, ids, 30, 14), ids => new EscortCommand(1, ids, 2),
                     ids => new RetreatCommand(1, ids),
                 })
        {
            var world = NewWorld();
            var platoon = Create(world, 1, 1, 3, 7);
            world.Issue(new MoveCommand(1, [1, 3, 7], 20, 14));
            world.Step();
            world.Issue(make([1, 3, 7]));
            world.Step();
            Assert.All(platoon.Members, m => Assert.NotEqual(PlatoonMemberFlags.None, m.Flags & PlatoonMemberFlags.Detached));
            // The next order to the whole platoon takes them back.
            world.Issue(new MoveCommand(1, [1, 3, 7], 24, 14));
            world.Step();
            Assert.All(platoon.Members, m => Assert.Equal(PlatoonMemberFlags.None, m.Flags & PlatoonMemberFlags.Detached));
        }
    }

    [Fact]
    public void Firing_at_a_point_is_an_order_to_the_whole_platoon_that_frees_its_units()
    {
        var world = NewWorld();
        var platoon = Create(world, 1, 1, 3, 7);
        world.Issue(new FireAtPointCommand(1, [1, 3, 7], 30, 14));
        world.Step();
        Assert.Equal(PlatoonOrder.AttackPoint, platoon.Order);
        Assert.Equal((30, 14), platoon.TargetCell);
        Assert.True(platoon.Has(PlatoonFlags.FreeUnits));
        AssertConsistent(world);
    }

    [Fact]
    public void Bad_commands_do_not_disturb_a_world_without_platoons()
    {
        var world = NewWorld();
        var control = NewWorld();
        world.Issue(new CreatePlatoonCommand(1, null!));
        world.Issue(new RotatePlatoonCommand(1, 5, int.MaxValue));
        world.Step();
        control.Step();
        Assert.Equal(control.StateHash(), world.StateHash());
    }

    // ---------------------------------------------------------------- codec, replay, snapshot

    [Fact]
    public void Platoon_commands_round_trip_through_json()
    {
        Command[] commands =
        [
            new CreatePlatoonCommand(1, [3, 4, 5]), new AddToPlatoonCommand(1, 2, [8]), new RemoveFromPlatoonCommand(1, [8, 9]),
            new DisposePlatoonCommand(1, 2), new SetPlatoonFormationCommand(1, 2, PlatoonFormation.Columns4),
            new RotatePlatoonCommand(1, 2, -64), new SetPlatoonTypeCommand(1, 2, true),
            new SetPlatoonMovementModeCommand(1, 2, PlatoonMovementMode.FollowEnemy), new SetPlatoonLightsCommand(1, 2, PlatoonLights.On),
            new SetPlatoonWallsCommand(1, 2, true), new FireAtPointCommand(1, [3, 4], 20, 30),
        ];
        foreach (var command in commands)
        {
            var json = CommandCodec.ToJson(command);
            var back = CommandCodec.FromJson(json);
            Assert.Equal(command.GetType(), back.GetType());
            Assert.Equal(json, CommandCodec.ToJson(back));
            Assert.Equal(command, back, CommandComparer.Instance);
        }
    }

    private sealed class CommandComparer : IEqualityComparer<Command>
    {
        public static readonly CommandComparer Instance = new();
        public bool Equals(Command? x, Command? y) => x != null && y != null && CommandCodec.ToJson(x) == CommandCodec.ToJson(y);
        public int GetHashCode(Command command) => CommandCodec.ToJson(command).GetHashCode();
    }

    /// <summary>The same commands, written to JSON and read back, play the same game tick for tick.</summary>
    [Fact]
    public void Recorded_platoon_commands_replay_to_the_same_hashes()
    {
        var script = new (int Tick, Command Command)[]
        {
            (2, new CreatePlatoonCommand(1, [1, 3, 5, 7])),
            (2, new CreatePlatoonCommand(2, [2, 4, 6])),
            (10, new SetPlatoonFormationCommand(1, 1, PlatoonFormation.Line)),
            (12, new MoveCommand(1, [1, 3, 5, 7], 30, 12)),
            (30, new RotatePlatoonCommand(1, 1, 64)),
            (40, new AttackCommand(2, [2, 4, 6], 1)),
            (60, new AddToPlatoonCommand(1, 1, [9])),
            (80, new SetPlatoonTypeCommand(1, 1, true)),
            (120, new DisposePlatoonCommand(2, 2)),
        };
        var live = NewWorld();
        var replayed = NewWorld();
        var recorded = script.Select(s => (s.Tick, Json: CommandCodec.ToJson(s.Command))).ToList();
        for (var tick = 0; tick < 400; tick++)
        {
            foreach (var s in script.Where(s => s.Tick == tick))
                live.Issue(s.Command);
            foreach (var r in recorded.Where(r => r.Tick == tick))
                replayed.Issue(CommandCodec.FromJson(r.Json));
            live.Step();
            replayed.Step();
            AssertConsistent(live);
            Assert.True(live.StateHash() == replayed.StateHash(), $"diverged at tick {tick}");
        }

        Assert.NotEmpty(live.Platoons);
    }

    [Fact]
    public void A_snapshot_carries_the_platoons_and_the_restored_world_goes_on_the_same()
    {
        var live = NewWorld();
        var first = Create(live, 1, 1, 3, 5, 7);
        Create(live, 2, 2, 4);
        live.Issue(new SetPlatoonFormationCommand(1, first.Id, PlatoonFormation.Square));
        live.Issue(new SetPlatoonTypeCommand(1, first.Id, true));
        live.Issue(new RotatePlatoonCommand(1, first.Id, 64));
        live.Issue(new MoveCommand(1, [1, 3, 5, 7], 25, 25));
        Run(live, 50);
        live.ScriptKillUnit(1); // the leader goes: the layout has been through a handover
        Run(live, 5);

        var json = JsonSerializer.Serialize(live.CaptureSnapshot());
        Assert.Contains("Platoons", json);
        var restored = NewWorld();
        restored.ApplySnapshot(JsonSerializer.Deserialize<WorldSnapshot>(json)!);
        AssertConsistent(restored);
        Assert.Equal(live.StateHash(), restored.StateHash());
        Assert.Equal(json, JsonSerializer.Serialize(restored.CaptureSnapshot()));

        for (var i = 0; i < 200; i++)
        {
            if (i == 20)
            {
                live.ScriptKillUnit(3);
                restored.ScriptKillUnit(3);
            }

            live.Step();
            restored.Step();
            Assert.True(live.StateHash() == restored.StateHash(), $"diverged at tick {live.Tick}");
        }

        Assert.Equal(live.Platoons.Select(p => p.Id), restored.Platoons.Select(p => p.Id));
        Assert.Equal(Layout(live.Platoons.First()), Layout(restored.Platoons.First()));
        // Ids go on where they left off.
        Assert.Equal(live.Platoons.Max(p => p.Id) + 1, Create(restored, 1, 9).Id);
    }

    [Fact]
    public void A_hand_made_snapshot_cannot_break_the_platoons()
    {
        var live = NewWorld();
        Create(live, 1, 1, 3);
        var snapshot = JsonSerializer.Deserialize<WorldSnapshot>(JsonSerializer.Serialize(live.CaptureSnapshot()))!;
        var p = snapshot.Platoons![0];
        p.Members = [[1, 5, 5, 0], [3, 999999, -999999, 0xFF], [3, 1, 1, 0], [2, 0, 0, 0], [999, 0, 0, 0], [1, 2]]; // moved leader, huge offsets, twice, enemy, unknown, short
        p.Kind = 77;
        p.Flags = -1;
        p.Banner = 50;
        snapshot.Platoons.Add(new PlatoonSnapshot { Id = 9, Owner = 1, Members = [[99, 0, 0, 0]] }); // nobody left: dropped
        snapshot.Platoons.Add(null!);

        var restored = NewWorld();
        restored.ApplySnapshot(snapshot);
        AssertConsistent(restored);
        var platoon = Assert.Single(restored.Platoons);
        Assert.Equal([(1, 0, 0), (3, Platoon.MaxOffset - 5, -Platoon.MaxOffset - 5)], Layout(platoon));
        Assert.Equal(PlatoonKind.Ground, platoon.Kind);
        Assert.Equal(1, platoon.Banner);
        Assert.Equal(2, Create(restored, 1, 5).Id);
    }
}
