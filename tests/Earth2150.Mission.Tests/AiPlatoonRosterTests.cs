using Earth2150.AI;
using Earth2150.Simulation;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;
using Xunit;

namespace Earth2150.Mission.Tests;

/// <summary>The computer player's platoon roster (issue #10): the script's platoons as real simulation platoons.</summary>
public class AiPlatoonRosterTests
{
    private static readonly WeaponStats Gun = new() { Id = "TESTGUN", Range = Fix.FromInt(6), Damage = 30, ShootDelay = 12, ProjectileSpeed = Fix.FromRatio(1, 2) };
    private static readonly UnitStats Tank = new() { MaxHp = 300, Cost = 400, Weapons = [Gun] };
    private static readonly UnitStats Helicopter = new() { MaxHp = 200, Weapons = [Gun], Movement = MovementClass.Air };
    private static readonly UnitStats Harvester = new() { MaxHp = 200, Harvest = new HarvestStats { Mode = HarvestMode.Dig } };

    private const int Player = 1;

    private static SimWorld NewWorld() => new(new NavGrid(64, 64), seed: 7) { StatsResolver = _ => Tank };

    private static Unit Spawn(SimWorld world, UnitStats stats, int x, int y) => world.SpawnUnit("X", Player, FixVec2.CellCenter(x, y), 0, stats);

    /// <summary>A roster and the commands it gives, applied to the world.</summary>
    private sealed class Rig(SimWorld world)
    {
        public AiPlatoonRoster Roster { get; } = new(world, Player);
        public List<Command> Commands { get; } = [];
        public Func<Unit, bool> Eligible { get; set; } = _ => true;
        public Func<Platoon, bool> AtHome { get; set; } = _ => true;

        public void Issue(Command command)
        {
            Commands.Add(command);
            world.Issue(command);
        }

        /// <summary>One decision and the ticks the commands need to take effect.</summary>
        public void Think(AiPlatoons? settings, int ticks = 2)
        {
            Roster.Update(settings, world.Units.Where(u => u.Owner == Player && !u.IsStructure).ToList(), Eligible, AtHome, Issue);
            for (var i = 0; i < ticks; i++)
                world.Step();
        }

        /// <summary>The start of a decision, as the AI makes it: the new members wait for <see cref="Flush"/>.</summary>
        public void Plan(AiPlatoons? settings) =>
            Roster.Plan(settings, world.Units.Where(u => u.Owner == Player && !u.IsStructure).ToList(), Eligible, AtHome, Issue);

        public void Flush() => Roster.Flush(Eligible, AtHome, Issue);
    }

    private static List<Platoon> Mine(SimWorld world) => world.Platoons.Where(p => p.Owner == Player).ToList();

    private static int GuardCount(AiPlatoonRoster roster)
    {
        var guard = new HashSet<int>();
        roster.CollectGuard(guard);
        return guard.Count;
    }

    [Theory]
    [InlineData(3, 2, 2, 0, 0, 0)] // skirmish Easy
    [InlineData(4, 5, 2, 0, 0, 0)] // Normal
    [InlineData(6, 4, 3, 0, 0, 0)]
    [InlineData(4, 1, 1, 4, 2, 1)] // with helicopters
    public void New_units_fill_the_platoons_by_the_rule_of_Guard(int size, int offensive, int defensive, int airSize, int airOffensive, int airDefensive)
    {
        var settings = new AiPlatoons(size, offensive, defensive, airSize, airOffensive, airDefensive);
        var world = NewWorld();
        var rig = new Rig(world);
        var tanks = 0;
        for (var n = 1; n <= settings.GroundLimit + 3; n++)
        {
            Spawn(world, Tank, 4 + n % 20, 4 + n / 20);
            tanks++;
            rig.Think(settings, 1);
            rig.Think(settings, 1);
            rig.Think(settings, 2);
            var guard = 0;
            foreach (var slot in rig.Roster.Slots.Where(s => s is { Defensive: true, Air: false }))
                guard += rig.Roster.PlatoonIn(slot)?.Members.Count ?? 0;
            Assert.Equal(settings.Guard(tanks, air: false), guard);
        }

        // Past the limit nothing more joins.
        Assert.Equal(settings.GroundLimit, Mine(world).Where(p => p.Kind == PlatoonKind.Ground).Sum(p => p.Members.Count));
        Assert.All(Mine(world), p => Assert.True(p.Members.Count <= Math.Max(size, airSize)));
    }

    [Fact]
    public void Aircraft_fill_air_platoons_and_units_that_cannot_join_stay_out()
    {
        var settings = new AiPlatoons(2, 1, 0, 2, 1, 0);
        var world = NewWorld();
        var rig = new Rig(world);
        var harvester = Spawn(world, Harvester, 10, 10);
        var tank = Spawn(world, Tank, 11, 10);
        var helicopter = Spawn(world, Helicopter, 12, 10);
        rig.Think(settings);
        rig.Think(settings);
        Assert.Equal(0, harvester.PlatoonId);
        Assert.Equal(PlatoonKind.Ground, world.FindPlatoon(tank.PlatoonId)!.Kind);
        Assert.Equal(PlatoonKind.Air, world.FindPlatoon(helicopter.PlatoonId)!.Kind);
        Assert.NotEqual(tank.PlatoonId, helicopter.PlatoonId);
    }

    [Fact]
    public void Platoons_are_set_up_in_the_computer_players_way()
    {
        var settings = new AiPlatoons(6, 1, 1, 0, 0, 0);
        var world = NewWorld();
        var rig = new Rig(world);
        for (var i = 0; i < 12; i++)
            Spawn(world, Tank, 10 + i % 6, 10 + i / 6);
        for (var i = 0; i < 4; i++)
            rig.Think(settings);
        var platoons = Mine(world);
        Assert.Equal(2, platoons.Count);
        foreach (var platoon in platoons)
        {
            Assert.Equal(PlatoonMovementMode.FollowEnemy, platoon.MovementMode);
            Assert.True(platoon.Has(PlatoonFlags.KeepFormation));
            // Four to a row.
            for (var i = 0; i < platoon.Members.Count; i++)
                Assert.Equal((i % 4, i / 4), (platoon.Members[i].Dx, platoon.Members[i].Dy));
        }

        var defensive = platoons.Single(p => p.Has(PlatoonFlags.HqDefense));
        var offensive = platoons.Single(p => !p.Has(PlatoonFlags.HqDefense));
        Assert.Equal(6, defensive.Members.Count);
        Assert.Equal(6, offensive.Members.Count);
        Assert.Equal(6, GuardCount(rig.Roster));
        Assert.True(rig.Roster.InDefensivePlatoon(world.Find(defensive.LeaderId)!));
        Assert.False(rig.Roster.InDefensivePlatoon(world.Find(offensive.LeaderId)!));
    }

    [Fact]
    public void A_platoon_that_was_ordered_is_not_made_twice()
    {
        var settings = new AiPlatoons(4, 1, 0, 0, 0, 0);
        var world = NewWorld();
        var rig = new Rig(world);
        Spawn(world, Tank, 10, 10);
        Spawn(world, Tank, 11, 10);
        rig.Think(settings, 0); // the platoon is ordered, the world has not stepped yet
        rig.Think(settings, 0);
        rig.Think(settings, 3);
        Assert.Single(rig.Commands.OfType<CreatePlatoonCommand>());
        Assert.Single(Mine(world));
        Assert.Equal(2, Mine(world)[0].Members.Count);
    }

    [Fact]
    public void New_members_go_in_after_the_orders_of_the_decision_so_an_order_to_the_whole_platoon_stays_whole()
    {
        var settings = new AiPlatoons(6, 1, 0, 0, 0, 0);
        var world = NewWorld();
        var rig = new Rig(world);
        Spawn(world, Tank, 10, 10);
        Spawn(world, Tank, 11, 10);
        rig.Think(settings);
        rig.Think(settings);
        var platoon = Mine(world).Single();
        var joining = Spawn(world, Tank, 12, 10);
        var scout = Spawn(world, Tank, 13, 10);

        rig.Commands.Clear();
        rig.Plan(settings);
        Assert.DoesNotContain(rig.Commands, c => c is AddToPlatoonCommand or CreatePlatoonCommand); // chosen, not sent yet
        // The decision orders the platoon as it is, and sends one of the chosen units on another job.
        rig.Issue(new MoveCommand(Player, platoon.Members.Select(m => m.UnitId).ToList(), 40, 40));
        rig.Eligible = u => u.Id != scout.Id;
        rig.Flush();
        world.Step();

        Assert.Equal(platoon.Id, joining.PlatoonId);
        Assert.Equal(0, scout.PlatoonId);
        Assert.Equal(PlatoonOrder.Move, platoon.Order);
        Assert.All(platoon.Members, m => Assert.Equal(PlatoonMemberFlags.None, m.Flags & PlatoonMemberFlags.Detached));
    }

    [Fact]
    public void A_platoon_whose_leader_is_lost_before_the_next_decision_is_still_found()
    {
        var settings = new AiPlatoons(4, 1, 0, 0, 0, 0);
        var world = NewWorld();
        var rig = new Rig(world);
        var leader = Spawn(world, Tank, 10, 10);
        var other = Spawn(world, Tank, 11, 10);
        rig.Think(settings, 1);
        Assert.Equal(leader.PlatoonId, other.PlatoonId);
        world.ScriptKillUnit(leader.Id);
        world.Step();
        for (var i = 0; i < 3; i++)
            rig.Think(settings, 10);
        var slot = rig.Roster.Slots.Single();
        Assert.Equal(other.PlatoonId, rig.Roster.PlatoonIn(slot)?.Id);
        Assert.Single(rig.Commands.OfType<CreatePlatoonCommand>());
    }

    [Fact]
    public void A_platoon_made_for_a_slot_the_script_drops_before_the_next_decision_is_dissolved()
    {
        var world = NewWorld();
        var rig = new Rig(world);
        var a = Spawn(world, Tank, 10, 10);
        Spawn(world, Tank, 11, 10);
        rig.Think(new AiPlatoons(4, 1, 0, 0, 0, 0), 1); // made, not yet followed
        Assert.NotEqual(0, a.PlatoonId);
        rig.Think(new AiPlatoons(4, 0, 0, 0, 0, 0)); // the script asks for no platoon any more
        Assert.Empty(Mine(world));
    }

    [Fact]
    public void A_platoon_away_is_not_topped_up_and_a_member_that_left_is_made_up_for()
    {
        var settings = new AiPlatoons(2, 2, 0, 0, 0, 0);
        var world = NewWorld();
        var rig = new Rig(world);
        var a = Spawn(world, Tank, 10, 10);
        var b = Spawn(world, Tank, 11, 10);
        rig.Think(settings);
        rig.Think(settings);
        var first = world.FindPlatoon(a.PlatoonId)!;
        Assert.Equal(2, first.Members.Count);

        // A member leaves: the next new unit takes its place.
        world.Issue(new RemoveFromPlatoonCommand(Player, [b.Id]));
        world.Step();
        rig.Eligible = u => u.Id != b.Id;
        var c = Spawn(world, Tank, 12, 10);
        rig.Think(settings);
        rig.Think(settings);
        Assert.Equal(first.Id, c.PlatoonId);

        // The platoon is away (on an attack): the next unit starts the second one.
        rig.AtHome = p => p.Id != first.Id;
        var d = Spawn(world, Tank, 13, 10);
        rig.Think(settings);
        rig.Think(settings);
        Assert.NotEqual(0, d.PlatoonId);
        Assert.NotEqual(first.Id, d.PlatoonId);
    }

    [Fact]
    public void Fewer_platoons_in_the_script_dissolve_the_surplus_and_none_dissolve_all()
    {
        var world = NewWorld();
        var rig = new Rig(world);
        var settings = new AiPlatoons(2, 2, 0, 0, 0, 0);
        var units = Enumerable.Range(0, 4).Select(i => Spawn(world, Tank, 10 + i, 10)).ToList();
        for (var i = 0; i < 4; i++)
            rig.Think(settings);
        Assert.Equal(2, Mine(world).Count);

        // The script now sizes one offensive platoon: one platoon goes, its units are free to be put elsewhere.
        rig.Think(new AiPlatoons(2, 1, 0, 0, 0, 0));
        Assert.Single(Mine(world));
        Assert.Equal(2, units.Count(u => u.PlatoonId == 0)); // the units of the dissolved platoon are free again
        rig.Think(new AiPlatoons(2, 1, 0, 0, 0, 0));

        // No platoons in the script at all: all dissolve.
        rig.Think(null);
        Assert.Empty(Mine(world));
        Assert.False(rig.Roster.Active);
    }

    [Fact]
    public void A_platoon_taken_apart_from_outside_is_made_again_from_its_units()
    {
        var settings = new AiPlatoons(3, 1, 0, 0, 0, 0);
        var world = NewWorld();
        var rig = new Rig(world);
        var units = Enumerable.Range(0, 3).Select(i => Spawn(world, Tank, 10 + i, 10)).ToList();
        rig.Think(settings);
        rig.Think(settings);
        var first = Mine(world).Single();

        world.Issue(new DisposePlatoonCommand(Player, first.Id)); // the player (or a script) dissolved it
        world.Step();
        Assert.Empty(Mine(world));
        rig.Think(settings);
        rig.Think(settings);
        rig.Think(settings);
        var again = Mine(world).Single();
        Assert.NotEqual(first.Id, again.Id);
        Assert.Equal(units.Select(u => u.Id).Order(), again.Members.Select(m => m.UnitId).Order());
    }

    [Fact]
    public void The_platoon_goes_on_when_its_leader_is_taken_out_and_is_laid_out_again()
    {
        var settings = new AiPlatoons(6, 1, 0, 0, 0, 0);
        var world = NewWorld();
        var rig = new Rig(world);
        var units = Enumerable.Range(0, 6).Select(i => Spawn(world, Tank, 10 + i, 10)).ToList();
        for (var i = 0; i < 3; i++)
            rig.Think(settings);
        var platoon = Mine(world).Single();
        var leader = platoon.LeaderId;
        var formations = rig.Commands.OfType<SetPlatoonFormationCommand>().Count();

        world.Capture(world.Find(leader)!, 2); // a repair unit of the enemy took the leader over
        rig.Eligible = u => u.Owner == Player && u.Id != leader;
        for (var i = 0; i < 3; i++)
            rig.Think(settings);
        Assert.Same(platoon, Mine(world).Single());
        Assert.NotEqual(leader, platoon.LeaderId);
        Assert.Equal(5, platoon.Members.Count);
        Assert.True(rig.Commands.OfType<SetPlatoonFormationCommand>().Count() > formations, "the smaller platoon is laid out again");
        for (var i = 0; i < platoon.Members.Count; i++)
            Assert.Equal((i % 4, i / 4), (platoon.Members[i].Dx, platoon.Members[i].Dy));
    }

    [Fact]
    public void The_script_changing_the_size_makes_the_platoon_grow_or_stop_taking_units()
    {
        var world = NewWorld();
        var rig = new Rig(world);
        var small = new AiPlatoons(2, 1, 0, 0, 0, 0);
        var big = new AiPlatoons(4, 1, 0, 0, 0, 0);
        var units = Enumerable.Range(0, 4).Select(i => Spawn(world, Tank, 10 + i, 10)).ToList();
        for (var i = 0; i < 3; i++)
            rig.Think(small);
        var platoon = Mine(world).Single();
        Assert.Equal(2, platoon.Members.Count);

        for (var i = 0; i < 3; i++)
            rig.Think(big); // the script sizes it for four now
        Assert.Same(platoon, Mine(world).Single());
        Assert.Equal(4, platoon.Members.Count);

        for (var i = 0; i < 3; i++)
            rig.Think(small); // and back: nothing is taken out, nothing more is taken in
        Assert.Equal(4, Mine(world).Single().Members.Count);
        var extra = Spawn(world, Tank, 20, 20);
        for (var i = 0; i < 3; i++)
            rig.Think(small);
        Assert.Equal(0, extra.PlatoonId);
    }

    [Fact]
    public void Two_rosters_in_equal_worlds_give_the_same_commands()
    {
        List<Command> Run()
        {
            var world = NewWorld();
            var rig = new Rig(world);
            var settings = new AiPlatoons(3, 2, 1, 2, 1, 0);
            for (var i = 0; i < 15; i++)
            {
                Spawn(world, i % 4 == 3 ? Helicopter : Tank, 5 + i, 8);
                rig.Think(settings);
            }

            return rig.Commands;
        }

        var first = Run();
        var second = Run();
        Assert.Equal(first.Count, second.Count);
        Assert.NotEmpty(first);
        for (var i = 0; i < first.Count; i++)
            Assert.Equal(first[i].GetType(), second[i].GetType());
        Assert.Equal(first.OfType<CreatePlatoonCommand>().Select(c => string.Join(",", c.UnitIds)),
            second.OfType<CreatePlatoonCommand>().Select(c => string.Join(",", c.UnitIds)));
    }
}
