using Earth2150.Simulation;
using Earth2150.Simulation.Units;

namespace Earth2150.Controls;

/// <summary>
/// The numbers the player sees on its platoons (the icons at the top left, below the goals, the platoons tab, Alt+1…0): each platoon gets the
/// lowest number no other platoon of the player has, when it is first seen, and keeps it as long as it exists; a number that
/// became free (the platoon was disbanded or lost) goes to the next platoon formed. Only a presentation of the HUD: the
/// simulation's own banner and number (<see cref="Platoon.Number"/>, counted per banner) name the platoon, and nothing in a game's
/// state depends on these numbers. Godot-free (linked into the tests).
/// </summary>
public sealed class PlatoonNumbers
{
    private readonly Dictionary<int, int> _numbers = [];
    private readonly HashSet<int> _taken = [];
    private readonly List<int> _gone = [];
    private readonly List<Platoon> _fresh = [];
    private readonly Comparison<Platoon> _byNumber;

    /// <summary>The HUD asks every frame (the icons at the top left): nothing here allocates once the platoons are known.</summary>
    public PlatoonNumbers() => _byNumber = (a, b) => NumberOf(a.Id).CompareTo(NumberOf(b.Id));

    /// <summary>The number of a platoon after the last <see cref="Update"/>, 0 for one that is not known.</summary>
    public int NumberOf(int platoonId) => _numbers.GetValueOrDefault(platoonId);

    /// <summary>Forgets the platoons that are gone and numbers the new ones of <paramref name="player"/> (in id order).</summary>
    public void Update(SimWorld world, int player)
    {
        _gone.Clear();
        foreach (var (id, number) in _numbers)
        {
            if (world.FindPlatoon(id) is not { } platoon || platoon.Owner != player)
                _gone.Add(id);
            else
                _taken.Add(number);
        }

        foreach (var id in _gone)
        {
            _taken.Remove(_numbers[id]);
            _numbers.Remove(id);
        }

        _fresh.Clear();
        var platoons = world.Platoons;
        for (var i = 0; i < platoons.Count; i++)
        {
            if (platoons[i].Owner == player && !_numbers.ContainsKey(platoons[i].Id))
                _fresh.Add(platoons[i]);
        }

        foreach (var platoon in _fresh)
        {
            var number = 1;
            while (_taken.Contains(number))
                number++;
            _numbers[platoon.Id] = number;
            _taken.Add(number);
        }
    }

    /// <summary>The player's platoons by number, lowest first (<see cref="Update"/> first).</summary>
    public void Sorted(SimWorld world, int player, List<Platoon> into)
    {
        PlatoonSelection.OwnPlatoons(world, player, into);
        into.Sort(_byNumber);
    }

    /// <summary>The player's platoon with this number, or null.</summary>
    public Platoon? WithNumber(SimWorld world, int player, int number)
    {
        var platoons = world.Platoons;
        for (var i = 0; i < platoons.Count; i++)
        {
            if (platoons[i].Owner == player && NumberOf(platoons[i].Id) == number)
                return platoons[i];
        }

        return null;
    }
}
