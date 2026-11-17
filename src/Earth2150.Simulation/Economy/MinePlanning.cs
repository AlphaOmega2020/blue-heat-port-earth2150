using Earth2150.Simulation.Math;

namespace Earth2150.Simulation.Economy;

/// <summary>
/// What a computer player weighs about ED's mines (SimWorld.Containers), as plain arithmetic: integers and fixed point, the
/// same on every peer. A mine gives one container in 218 ticks at best, whatever ore lies around it, so income grows with
/// mines, not with transporters or new ground.
/// </summary>
public static class MinePlanning
{
    /// <summary>Containers a field must hold per mine on it for another mine to pay: about three and a half minutes of a mine's work.</summary>
    public const int ContainersPerMine = 20;

    /// <summary>Whether a field with <paramref name="ore"/> left holds enough for one mine more than the <paramref name="mines"/> on it.</summary>
    /// <param name="ore">Ore left in the field.</param>
    /// <param name="mines">Mines working it (<see cref="MinesOn"/>).</param>
    /// <param name="orePerContainer">Ore a container takes (the game type changes it, SimWorld.GameRules).</param>
    public static bool FieldHoldsAnotherMine(int ore, int mines, int orePerContainer) =>
        ore >= ContainersPerMine * orePerContainer * (mines + 1);

    /// <summary>How many of the mines at <paramref name="anchors"/> reach a cell of the field.</summary>
    public static int MinesOn(IReadOnlyList<(int X, int Y)> field, IEnumerable<(int X, int Y)> anchors)
    {
        var count = 0;
        foreach (var (ax, ay) in anchors)
        {
            foreach (var (x, y) in field)
            {
                if (System.Math.Max(System.Math.Abs(x - ax), System.Math.Abs(y - ay)) > SimWorld.MineRadius)
                    continue;
                count++;
                break;
            }
        }

        return count;
    }

    /// <summary>The transporters a mine can use: as many as it takes for one to be there when a container is ready, at most <paramref name="most"/>.</summary>
    /// <param name="haulCells">Cells from the mine to the refinery.</param>
    /// <param name="speed">The transporter's speed in cells per second.</param>
    /// <param name="loadTicks">Ticks to load, and again to unload.</param>
    /// <param name="containerTicks">Ticks from one container of the mine to the next.</param>
    /// <param name="most">The computer player's limit per mine.</param>
    public static int Transporters(int haulCells, Fix speed, int loadTicks, int containerTicks, int most)
    {
        var limit = System.Math.Max(most, 1);
        if (speed <= Fix.Zero || containerTicks <= 0)
            return limit;
        var roundTrip = (Fix.FromInt(2 * haulCells * SimWorld.TicksPerSecond) / speed).RoundToInt() + 2 * loadTicks;
        return System.Math.Clamp((roundTrip + containerTicks - 1) / containerTicks, 1, limit);
    }
}
