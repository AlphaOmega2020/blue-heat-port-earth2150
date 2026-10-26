using Earth2150.Controls;
using Earth2150.Simulation;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;
using Xunit;

namespace Earth2150.Controls.Tests;

/// <summary>The numbers on the platoons (the icons in the top left corner, the tab, Alt+1…0): lowest free, kept while the platoon lives.</summary>
public class PlatoonNumbersTests
{
    private static readonly WeaponStats Gun = new() { Id = "G", Range = Fix.FromInt(6), Damage = 30 };
    private static readonly UnitStats Tank = new() { MaxHp = 300, Weapons = [Gun] };

    private static SimWorld NewWorld() => new(new NavGrid(64, 64), seed: 5);

    private static Platoon Form(SimWorld world, int owner, int x)
    {
        var a = world.SpawnUnit("T", owner, FixVec2.CellCenter(x, 5), 0, Tank);
        var b = world.SpawnUnit("T", owner, FixVec2.CellCenter(x + 1, 5), 0, Tank);
        world.Issue(new CreatePlatoonCommand(owner, [a.Id, b.Id]));
        world.Step();
        return world.Platoons.Last();
    }

    private static List<int> Order(PlatoonNumbers numbers, SimWorld world, int player)
    {
        var list = new List<Platoon>();
        numbers.Sorted(world, player, list);
        return list.Select(p => numbers.NumberOf(p.Id)).ToList();
    }

    [Fact]
    public void Platoons_are_numbered_from_one_in_the_order_they_are_formed_whatever_their_banner()
    {
        var world = NewWorld();
        var numbers = new PlatoonNumbers();
        var platoons = Enumerable.Range(0, 4).Select(i => Form(world, 1, 5 + i * 3)).ToList();
        numbers.Update(world, 1);
        Assert.Equal([1, 2, 3, 4], platoons.Select(p => numbers.NumberOf(p.Id)));
        Assert.Equal([1, 2, 3, 4], Order(numbers, world, 1));
        Assert.Equal(platoons[2], numbers.WithNumber(world, 1, 3));
        Assert.Null(numbers.WithNumber(world, 1, 5));
    }

    [Fact]
    public void A_platoon_keeps_its_number_and_a_number_that_became_free_goes_to_the_next_one_formed()
    {
        var world = NewWorld();
        var numbers = new PlatoonNumbers();
        var platoons = Enumerable.Range(0, 3).Select(i => Form(world, 1, 5 + i * 3)).ToList();
        numbers.Update(world, 1);

        world.Issue(new DisposePlatoonCommand(1, platoons[0].Id));
        world.Step();
        numbers.Update(world, 1);
        Assert.Equal([2, 3], Order(numbers, world, 1)); // the others are not renumbered
        Assert.Equal(0, numbers.NumberOf(platoons[0].Id));

        var fresh = Form(world, 1, 30);
        numbers.Update(world, 1);
        Assert.Equal(1, numbers.NumberOf(fresh.Id));
        Assert.Equal([1, 2, 3], Order(numbers, world, 1)); // the new one is the first icon again, although it is the newest

        world.Issue(new DisposePlatoonCommand(1, platoons[1].Id));
        world.Step();
        var another = Form(world, 1, 40);
        numbers.Update(world, 1);
        Assert.Equal(2, numbers.NumberOf(another.Id));
        Assert.Equal(3, numbers.NumberOf(platoons[2].Id));
    }

    [Fact]
    public void Only_the_platoons_of_the_player_count()
    {
        var world = NewWorld();
        var numbers = new PlatoonNumbers();
        Form(world, 2, 5);
        var mine = Form(world, 1, 10);
        numbers.Update(world, 1);
        Assert.Equal(1, numbers.NumberOf(mine.Id));
        Assert.Equal([1], Order(numbers, world, 1));
    }
}
