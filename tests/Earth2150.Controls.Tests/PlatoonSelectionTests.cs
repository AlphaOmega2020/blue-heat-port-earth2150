using Earth2150.Controls;
using Earth2150.Simulation;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;
using Earth2150.UI;
using Xunit;

namespace Earth2150.Controls.Tests;

/// <summary>Platoons and the selection, and what the platoon panels read from a platoon (issue #10).</summary>
public class PlatoonSelectionTests
{
    private static readonly WeaponStats Gun = new() { Id = "G", Range = Fix.FromInt(6), Damage = 30 };
    private static readonly UnitStats Tank = new() { MaxHp = 300, Weapons = [Gun] };
    private static readonly UnitStats Helicopter = new() { MaxHp = 200, Weapons = [Gun], Movement = MovementClass.Air };
    private static readonly UnitStats Truck = new() { MaxHp = 200 }; // no weapons: cannot join

    private static SimWorld NewWorld() => new(new NavGrid(64, 64), seed: 5);

    private static Unit Spawn(SimWorld world, int x, int y, UnitStats? stats = null, int owner = 1) =>
        world.SpawnUnit("T", owner, FixVec2.CellCenter(x, y), 0, stats ?? Tank);

    private static Platoon Form(SimWorld world, params Unit[] units)
    {
        world.Issue(new CreatePlatoonCommand(1, units.Select(u => u.Id).ToList()));
        world.Step();
        return world.Platoons.Last();
    }

    [Fact]
    public void Expand_adds_the_whole_platoon_of_every_unit_and_leaves_loose_units_alone()
    {
        var world = NewWorld();
        var (a, b, c, loose) = (Spawn(world, 5, 5), Spawn(world, 6, 5), Spawn(world, 7, 5), Spawn(world, 20, 20));
        Form(world, a, b, c);
        var into = new HashSet<int>();
        PlatoonSelection.Expand(world, [b.Id, loose.Id, 999], into);
        Assert.Equal(new HashSet<int> { a.Id, b.Id, c.Id, loose.Id, 999 }, into);
    }

    [Fact]
    public void Adding_several_units_grows_the_selection_but_keeps_the_add_mode_until_the_platoon_leaves_it()
    {
        var world = NewWorld();
        var (a, b, c, d, loose) = (Spawn(world, 5, 5), Spawn(world, 6, 5), Spawn(world, 7, 5), Spawn(world, 8, 5), Spawn(world, 20, 20));
        var platoon = Form(world, a, b);
        var selected = new HashSet<int> { a.Id, b.Id };
        var (platoons, joinable, scratch) = (new List<Platoon>(), new List<Unit>(), new List<int>());

        foreach (var added in new[] { c, d }) // Shift+click, one unit after the other
        {
            world.Issue(new AddToPlatoonCommand(1, platoon.Id, [added.Id]));
            world.Step();
            Assert.True(PlatoonSelection.Close(world, selected, scratch)); // the selection changed...
            PlatoonSelection.Split(world, selected, platoons, joinable);
            Assert.True(PlatoonSelection.KeepsAddMode(platoons, platoon.Id)); // ...and the mode goes on
        }

        Assert.Equal(4, platoon.Members.Count);
        PlatoonSelection.Split(world, [loose.Id], platoons, joinable);
        Assert.False(PlatoonSelection.KeepsAddMode(platoons, platoon.Id)); // another selection
        world.Issue(new DisposePlatoonCommand(1, platoon.Id));
        world.Step();
        PlatoonSelection.Split(world, selected, platoons, joinable);
        Assert.False(PlatoonSelection.KeepsAddMode(platoons, platoon.Id)); // disbanded
    }

    [Fact]
    public void Close_pulls_in_members_that_joined_or_were_taken_over_and_reports_it()
    {
        var world = NewWorld();
        var (a, b, c, d) = (Spawn(world, 5, 5), Spawn(world, 6, 5), Spawn(world, 7, 5), Spawn(world, 8, 5));
        var platoon = Form(world, a, b);
        var selected = new HashSet<int> { a.Id, b.Id };
        var scratch = new List<int>();
        Assert.False(PlatoonSelection.Close(world, selected, scratch));

        world.Issue(new AddToPlatoonCommand(1, platoon.Id, [c.Id, d.Id]));
        world.Step();
        Assert.True(PlatoonSelection.Close(world, selected, scratch));
        Assert.Equal(new HashSet<int> { a.Id, b.Id, c.Id, d.Id }, selected);
        Assert.False(PlatoonSelection.Close(world, selected, scratch));

        // A unit taken out stays selected on its own; the others keep their platoon.
        world.Issue(new RemoveFromPlatoonCommand(1, [d.Id]));
        world.Step();
        Assert.False(PlatoonSelection.Close(world, selected, scratch));
        Assert.Contains(d.Id, selected);
    }

    [Fact]
    public void Platoons_come_in_id_order_for_the_player_only()
    {
        var world = NewWorld();
        var first = Form(world, Spawn(world, 5, 5));
        Form(world, Spawn(world, 30, 30, owner: 2));
        var third = Form(world, Spawn(world, 9, 9));
        var list = new List<Platoon>();
        PlatoonSelection.OwnPlatoons(world, 1, list);
        Assert.Equal([first.Id, third.Id], list.Select(p => p.Id));
    }

    [Fact]
    public void Split_sorts_a_selection_into_platoons_and_joinable_units()
    {
        var world = NewWorld();
        var (a, b) = (Spawn(world, 5, 5), Spawn(world, 6, 5));
        var platoon = Form(world, a, b);
        var loose = Spawn(world, 10, 10);
        var truck = Spawn(world, 11, 10, Truck);
        var building = world.SpawnStructure("B", 1, (15, 15), 0, new UnitStats { MaxHp = 100, Speed = Fix.Zero, Structure = new StructureStats() }, [(15, 15)]);
        var platoons = new List<Platoon>();
        var joinable = new List<Unit>();
        PlatoonSelection.Split(world, [truck.Id, loose.Id, b.Id, a.Id, building.Id], platoons, joinable);
        Assert.Equal([platoon.Id], platoons.Select(p => p.Id));
        Assert.Equal([loose.Id], joinable.Select(u => u.Id));
    }

    [Fact]
    public void A_new_platoons_leader_is_of_the_commonest_kind_and_nearest_the_middle()
    {
        var world = NewWorld();
        var left = Spawn(world, 5, 10);
        var middle = Spawn(world, 10, 10);
        var right = Spawn(world, 15, 10);
        var heli = Spawn(world, 10, 10, Helicopter); // nearest the middle too, but a minority kind
        var order = PlatoonSelection.CreateOrder([right, heli, left, middle]);
        Assert.Equal([middle.Id, left.Id, right.Id, heli.Id], order); // the leader first, then by id (the helicopter is skipped by the platoon itself)

        // The order really makes the platoon the player meant: ground units, the middle one leading.
        world.Issue(new CreatePlatoonCommand(1, order));
        world.Step();
        var platoon = world.Platoons.Single();
        Assert.Equal(middle.Id, platoon.LeaderId);
        Assert.DoesNotContain(platoon.Members, m => m.UnitId == heli.Id);

        // Ties go to the lowest id.
        var a = Spawn(world, 40, 40);
        var b = Spawn(world, 42, 40);
        Assert.Equal(a.Id, PlatoonSelection.CreateOrder([b, a])[0]);
    }

    [Fact]
    public void What_the_HUD_reads_every_frame_allocates_nothing()
    {
        // The icons in the top left corner, the command card's layout buttons and the selection's split run every frame.
        var world = NewWorld();
        var units = new List<Unit>();
        for (var i = 0; i < 12; i++)
            units.Add(Spawn(world, 5 + i % 4, 5 + i / 4 * 2));
        var line = Form(world, units[0], units[1], units[2], units[3]);
        world.Issue(new SetPlatoonFormationCommand(1, line.Id, PlatoonFormation.Line));
        Form(world, units[4], units[5], units[6], units[7]);
        units.Add(Spawn(world, 30, 30)); // loose
        world.Step();
        var numbers = new PlatoonNumbers();
        var (sorted, platoons, joinable) = (new List<Platoon>(), new List<Platoon>(), new List<Unit>());
        PlatoonFormation? shape = null;
        void Frame()
        {
            numbers.Update(world, 1);
            numbers.Sorted(world, 1, sorted);
            numbers.WithNumber(world, 1, 2);
            foreach (var platoon in sorted)
                shape = PlatoonInfo.Formation(platoon);
            PlatoonSelection.Split(world, units, platoons, joinable);
        }

        for (var i = 0; i < 5; i++)
            Frame(); // numbers handed out, everything warmed up
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 100; i++)
            Frame();
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
        Assert.Equal(PlatoonFormation.Line, PlatoonInfo.Formation(line));
        Assert.Equal((2, 5), (platoons.Count, joinable.Count));
        Assert.NotNull(shape);
    }
}

public class PlatoonInfoTests
{
    private static readonly WeaponStats Gun = new() { Id = "G", Range = Fix.FromInt(6), Damage = 30 };
    private static readonly UnitStats Tank = new() { MaxHp = 300, Weapons = [Gun] };

    private static (SimWorld World, Platoon Platoon) Make(int count)
    {
        var world = new SimWorld(new NavGrid(64, 64), seed: 5);
        var units = Enumerable.Range(0, count).Select(i => world.SpawnUnit("T", 1, FixVec2.CellCenter(10 + i % 3, 10 + i / 3), 0, Tank)).ToList();
        world.Issue(new CreatePlatoonCommand(1, units.Select(u => u.Id).ToList()));
        world.Step();
        return (world, world.Platoons.Single());
    }

    private static void Do(SimWorld world, Command command)
    {
        world.Issue(command);
        world.Step();
    }

    [Fact]
    public void The_formation_is_recognised_whatever_the_turn_and_the_leader()
    {
        var (world, platoon) = Make(6);
        Assert.Equal(PlatoonFormation.Square, PlatoonInfo.Formation(platoon)); // made from a 3x2 block

        Do(world, new SetPlatoonFormationCommand(1, platoon.Id, PlatoonFormation.Line));
        Assert.Equal(PlatoonFormation.Line, PlatoonInfo.Formation(platoon));
        for (var i = 0; i < 4; i++)
        {
            Do(world, new RotatePlatoonCommand(1, platoon.Id, 64));
            Assert.Equal(PlatoonFormation.Line, PlatoonInfo.Formation(platoon));
        }

        Do(world, new RotatePlatoonCommand(1, platoon.Id, -64));
        Do(world, new SetPlatoonFormationCommand(1, platoon.Id, PlatoonFormation.Columns4));
        Assert.Equal(PlatoonFormation.Columns4, PlatoonInfo.Formation(platoon));

        // The leader changes (it dies): the shape is the same, the offsets are not.
        Do(world, new SetPlatoonFormationCommand(1, platoon.Id, PlatoonFormation.Line));
        var before = platoon.Members.Select(m => (m.Dx, m.Dy)).ToList();
        world.ScriptKillUnit(platoon.LeaderId);
        world.Step();
        Assert.NotEqual(before.Count, platoon.Members.Count);
        Assert.Equal(5, platoon.Members.Count);
    }

    [Fact]
    public void A_platoon_made_from_units_as_they_stood_has_no_formation_and_the_button_makes_a_line()
    {
        var world = new SimWorld(new NavGrid(64, 64), seed: 5);
        var cells = new[] { (10, 10), (13, 10), (11, 14), (20, 11) };
        var units = cells.Select(c => world.SpawnUnit("T", 1, FixVec2.CellCenter(c.Item1, c.Item2), 0, Tank)).ToList();
        world.Issue(new CreatePlatoonCommand(1, units.Select(u => u.Id).ToList()));
        world.Step();
        var platoon = world.Platoons.Single();
        Assert.Null(PlatoonInfo.Formation(platoon));
        Assert.Equal(PlatoonFormation.Line, PlatoonInfo.NextFormation(platoon));
        Do(world, new SetPlatoonFormationCommand(1, platoon.Id, PlatoonFormation.Line));
        Assert.Equal(PlatoonFormation.Square, PlatoonInfo.NextFormation(platoon));
        Do(world, new SetPlatoonFormationCommand(1, platoon.Id, PlatoonFormation.Square));
        Assert.Equal(PlatoonFormation.Line, PlatoonInfo.NextFormation(platoon));
    }

    [Fact]
    public void Mode_and_lights_cycle()
    {
        Assert.Equal(PlatoonMovementMode.HoldPosition, PlatoonInfo.Next(PlatoonMovementMode.FollowEnemy));
        Assert.Equal(PlatoonMovementMode.FollowEnemy, PlatoonInfo.Next(PlatoonMovementMode.HoldPosition));
        Assert.Equal(PlatoonLights.On, PlatoonInfo.Next(PlatoonLights.Auto));
        Assert.Equal(PlatoonLights.Off, PlatoonInfo.Next(PlatoonLights.On));
        Assert.Equal(PlatoonLights.Auto, PlatoonInfo.Next(PlatoonLights.Off));
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(0.3f)]
    [InlineData(1f)]
    public void Lights_on_shine_by_day_as_well_automatic_follows_the_darkness_and_off_shows_none(float darkness)
    {
        Assert.Equal(darkness, PlatoonInfo.LightStrength(PlatoonLights.Auto, darkness));
        Assert.Equal(0f, PlatoonInfo.LightStrength(PlatoonLights.Off, darkness));
        var on = PlatoonInfo.LightStrength(PlatoonLights.On, darkness);
        Assert.True(on >= darkness && on >= PlatoonInfo.LightsOnStrength, $"on {on} at darkness {darkness}");
        Assert.True(on > PlatoonInfo.LightStrength(PlatoonLights.Auto, 0f)); // unlike automatic, lit at noon
    }
}
