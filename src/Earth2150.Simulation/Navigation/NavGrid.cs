namespace Earth2150.Simulation.Navigation;

/// <summary>How a unit moves, deciding which cells it may enter.</summary>
public enum MovementClass
{
    /// <summary>Tracked, wheeled and walking units: land only.</summary>
    Ground,
    /// <summary>Hover and amphibious units: land and water.</summary>
    Hover,
    /// <summary>Ships: water only.</summary>
    Naval,
    /// <summary>Aircraft: anywhere on the map, ignoring terrain and buildings.</summary>
    Air,
}

/// <summary>
/// Per-cell movement cost. Ground cost: 0 = impassable for ground units, otherwise the cost multiplier (10 = normal).
/// A separate water flag lets hover units and ships use water cells; buildings block every class except air. Bridge decks
/// (<see cref="SetDeck"/>) carry ground units over water and block ships (they cannot pass under a bridge). Shallow
/// shore cells (<see cref="SetShallow"/>: only part of the cell is under water) carry hover units but not ships.
/// </summary>
public sealed class NavGrid
{
    public const byte Blocked = 0;
    public const byte Normal = 10;

    private readonly byte[] _terrainCost;
    private readonly bool[] _water;
    private readonly bool[] _deck;
    private readonly bool[] _shallow;
    private readonly int[] _occupancy;
    private readonly byte[] _class;

    /// <summary>The original's cell classes that decide a ground unit's speed (Earth2150.exe 0x6ABD00): 0 soil, 1 sand, 6 bank, 7 slope, 8 water, 9 deep water; bridges are 5.</summary>
    public const byte ClassSoil = 0, ClassSand = 1, ClassBridge = 5, ClassBank = 6, ClassSlope = 7, ClassWater = 8, ClassDeepWater = 9;

    /// <summary>
    /// Which of a vehicle's six movement delays (soil, road, sand, bank, water, deep water; <see cref="Units.UnitStats.MoveDelays"/>)
    /// a cell class uses (the table at 0x745D08, classes 0 to 10); -1: the cell is closed.
    /// </summary>
    public static int DelayFieldOf(int cellClass) => cellClass switch
    {
        0 or 2 => 0,
        4 or 5 => 1,
        1 or 3 or 7 => 2,
        6 => 3,
        8 => 4,
        9 or 10 => 5,
        _ => -1,
    };

    public int Width { get; }
    public int Height { get; }

    /// <summary>Incremented by every change of terrain cost, water or occupancy (pathfinders cache per-class costs).</summary>
    public int Version { get; private set; }

    /// <summary>
    /// Fills <paramref name="costs"/> (one byte per cell, row-major) with <see cref="Cost(int, int, MovementClass)"/>
    /// of every cell for <paramref name="movement"/>.
    /// </summary>
    internal void FillCosts(byte[] costs, MovementClass movement)
    {
        for (var i = 0; i < costs.Length; i++)
        {
            costs[i] = movement switch
            {
                MovementClass.Air => Normal,
                MovementClass.Naval => _water[i] && !_shallow[i] && !_deck[i] && _occupancy[i] == 0 ? Normal : Blocked,
                MovementClass.Hover => _occupancy[i] > 0 ? Blocked : _water[i] ? Normal : _terrainCost[i],
                _ => _occupancy[i] > 0 ? Blocked : _terrainCost[i],
            };
        }
    }

    public NavGrid(int width, int height, byte defaultCost = Normal)
    {
        Width = width;
        Height = height;
        _terrainCost = new byte[width * height];
        Array.Fill(_terrainCost, defaultCost);
        _water = new bool[width * height];
        _deck = new bool[width * height];
        _shallow = new bool[width * height];
        _occupancy = new int[width * height];
        _class = new byte[width * height];
    }

    /// <summary>Sets the cell's class (speed only; it changes no cell's passability, so caches stay valid).</summary>
    public void SetClass(int x, int y, byte cellClass)
    {
        if (InBounds(x, y))
            _class[y * Width + x] = cellClass;
    }

    /// <summary>The cell's class: a bridge deck is road, otherwise what the level set (soil by default).</summary>
    public byte ClassAt(int x, int y) => !InBounds(x, y) ? ClassSoil : _deck[y * Width + x] ? ClassBridge : _class[y * Width + x];

    public bool InBounds(int x, int y) => (uint)x < (uint)Width && (uint)y < (uint)Height;

    /// <summary>Ground cost of a cell (Blocked for cliffs/water as seen by ground units).</summary>
    public void SetTerrainCost(int x, int y, byte cost)
    {
        _terrainCost[y * Width + x] = cost;
        Version++;
    }

    /// <summary>Ground cost of the terrain itself, ignoring buildings (Blocked outside the map).</summary>
    public byte TerrainCost(int x, int y) => InBounds(x, y) ? _terrainCost[y * Width + x] : Blocked;

    /// <summary>Marks a cell as water: usable by hover units and ships.</summary>
    public void SetWater(int x, int y, bool water)
    {
        _water[y * Width + x] = water;
        Version++;
    }

    public bool IsWater(int x, int y) => InBounds(x, y) && _water[y * Width + x];

    /// <summary>Marks a cell as carrying a bridge deck: ships cannot pass under it (ground passability is set separately).</summary>
    public void SetDeck(int x, int y, bool deck)
    {
        if (!InBounds(x, y))
            return;
        _deck[y * Width + x] = deck;
        Version++;
    }

    public bool IsDeck(int x, int y) => InBounds(x, y) && _deck[y * Width + x];

    /// <summary>Marks a water cell as shallow shore (partly dry): hover units cross it, ships keep off it.</summary>
    public void SetShallow(int x, int y, bool shallow)
    {
        if (!InBounds(x, y))
            return;
        _shallow[y * Width + x] = shallow;
        Version++;
    }

    /// <summary>Marks cells as occupied/freed by a building footprint (reference counted).</summary>
    public void Occupy(int x, int y, bool occupied)
    {
        if (InBounds(x, y))
        {
            _occupancy[y * Width + x] += occupied ? 1 : -1;
            Version++;
        }
    }

    public bool IsOccupied(int x, int y) => InBounds(x, y) && _occupancy[y * Width + x] > 0;

    /// <summary>Ground movement cost of entering the cell, or 0 if it cannot be entered.</summary>
    public byte Cost(int x, int y) =>
        !InBounds(x, y) || _occupancy[y * Width + x] > 0 ? Blocked : _terrainCost[y * Width + x];

    /// <summary>Movement cost for a movement class, or 0 if the cell cannot be entered.</summary>
    public byte Cost(int x, int y, MovementClass movement)
    {
        if (!InBounds(x, y))
            return Blocked;
        var i = y * Width + x;
        switch (movement)
        {
            case MovementClass.Air:
                return Normal;
            case MovementClass.Naval:
                return _water[i] && !_shallow[i] && !_deck[i] && _occupancy[i] == 0 ? Normal : Blocked;
            case MovementClass.Hover:
                if (_occupancy[i] > 0)
                    return Blocked;
                return _water[i] ? Normal : _terrainCost[i];
            default:
                return Cost(x, y);
        }
    }

    public bool IsPassable(int x, int y) => Cost(x, y) != Blocked;

    public bool IsPassable(int x, int y, MovementClass movement) => Cost(x, y, movement) != Blocked;
}
