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
/// (<see cref="SetDeck(int, int, bool, int, int)"/>) carry ground units over water and block ships (they cannot pass under a bridge).
/// Bank cells (<see cref="SetBank"/>: only some corners under water) are ground like any other; hover units also cross wholly
/// submerged cells, and ships keep to those.
/// <para>A grid whose terrain was baked (<see cref="TerrainBake"/>, the surface of a level) also holds, as the original does, whether
/// the terrain lets a unit step from a cell to each of its neighbours (<see cref="StepOpen"/>, NavGrid.Steps.cs). A grid without
/// these steps (the tunnels) closes a diagonal beside any closed cell.</para>
/// </summary>
public sealed partial class NavGrid
{
    public const byte Blocked = 0;
    public const byte Normal = 10;

    private readonly byte[] _terrainCost;
    private readonly bool[] _water;
    private readonly bool[] _deck;
    private readonly bool[] _bank;
    private readonly int[] _occupancy;
    private readonly byte[] _class;
    private readonly byte[] _openCorners;
    private int _openCornerCells;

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
                MovementClass.Naval => _water[i] && !_bank[i] && !_deck[i] && _occupancy[i] == 0 ? Normal : Blocked,
                MovementClass.Hover => _occupancy[i] > 0 ? Blocked : _deck[i] || (_water[i] && !_bank[i]) ? Normal : _terrainCost[i],
                _ => _occupancy[i] > 0 ? Blocked : _deck[i] ? Normal : _terrainCost[i],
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
        _bank = new bool[width * height];
        _deckHeight = new int[width * height];
        _deckEnd = new sbyte[width * height];
        _occupancy = new int[width * height];
        _class = new byte[width * height];
        _openCorners = new byte[width * height];
    }

    /// <summary>Whether any building cell keeps a corner open for diagonal steps (the pathfinders check the rule only then).</summary>
    public bool HasOpenCorners => _openCornerCells > 0;

    /// <summary>
    /// Sets the corners of an occupied cell past which a diagonal step stays open (1 north-west, 2 north-east, 4 south-east, 8 south-west).
    /// They belong to the building whose mesh keeps them open: it clears them when it goes, even while a laser beam or a wall still
    /// blocks the cell (<c>SimWorld.ReleaseFootprint</c>, as the original stamps the cell again from what is left); a cell that
    /// nothing blocks any more loses them too (<see cref="Occupy"/>).
    /// </summary>
    public void SetOpenCorners(int x, int y, byte corners)
    {
        if (!InBounds(x, y))
            return;
        var i = y * Width + x;
        if (_openCorners[i] == 0 && corners != 0)
            _openCornerCells++;
        else if (_openCorners[i] != 0 && corners == 0)
            _openCornerCells--;
        _openCorners[i] = corners;
        Version++;
    }

    /// <summary>
    /// Whether a diagonal step from (<paramref name="x"/>, <paramref name="y"/>) by (<paramref name="dx"/>, <paramref name="dy"/>) may pass
    /// the cells beside it that block it: each is a building with the corner facing the step open (the original keeps a diagonal past a
    /// building's corner open where its mesh says so). Terrain that blocks a side cell closes the diagonal only where the grid holds no
    /// terrain steps (<see cref="HasSteps"/>): this is the rule of such a grid.
    /// </summary>
    public bool OpenCornerDiagonal(int x, int y, int dx, int dy, bool horizontalBlocked, bool verticalBlocked)
    {
        if (!horizontalBlocked && !verticalBlocked)
            return true;
        // The cell beside the start horizontally (x + dx, y) shows the corner at the centre of the block on its south side when the step
        // goes south, on its north side when it goes north; the one beside it vertically (x, y + dy) shows it on its east or west side.
        if (horizontalBlocked && !CornerOpen(x + dx, y, HorizontalSideCorner(dx, dy)))
            return false;
        return !verticalBlocked || CornerOpen(x, y + dy, VerticalSideCorner(dx, dy));
    }

    /// <summary>The corner (as <see cref="SetOpenCorners"/> numbers them) of the cell beside a diagonal step horizontally, (x + dx, y), that faces the step.</summary>
    public static int HorizontalSideCorner(int dx, int dy) => dx > 0 ? (dy > 0 ? 8 : 1) : (dy > 0 ? 4 : 2);

    /// <summary>The corner of the cell beside a diagonal step vertically, (x, y + dy), that faces the step.</summary>
    public static int VerticalSideCorner(int dx, int dy) => dy > 0 ? (dx > 0 ? 2 : 1) : (dx > 0 ? 4 : 8);

    /// <summary>The corners marked open on the cell (<see cref="SetOpenCorners"/>; 0 outside the map). They count only while the cell is occupied.</summary>
    public byte OpenCorners(int x, int y) => InBounds(x, y) ? _openCorners[y * Width + x] : (byte)0;

    private bool CornerOpen(int x, int y, int corner) =>
        InBounds(x, y) && _occupancy[y * Width + x] > 0 && (_openCorners[y * Width + x] & corner) != 0;

    /// <summary>Sets the cell's class (speed only; it changes no cell's passability, so caches stay valid).</summary>
    public void SetClass(int x, int y, byte cellClass)
    {
        if (InBounds(x, y))
            _class[y * Width + x] = cellClass;
    }

    /// <summary>The cell's class: a bridge deck is road, otherwise what the level set (soil by default).</summary>
    public byte ClassAt(int x, int y) => !InBounds(x, y) ? ClassSoil : _deck[y * Width + x] ? ClassBridge : _class[y * Width + x];

    /// <summary>The class the level, a terraform order or levelling under a building gave the cell, whatever a bridge deck over it shows (what a world snapshot carries).</summary>
    public byte GroundClassAt(int x, int y) => !InBounds(x, y) ? ClassSoil : _class[y * Width + x];

    /// <summary>Whether a value is one of the classes a cell can have apart from the bridge deck's (<see cref="ClassBridge"/> is no cell's own).</summary>
    public static bool IsGroundClass(int cellClass) => cellClass is ClassSoil or ClassSand or ClassBank or ClassSlope or ClassWater or ClassDeepWater;

    public bool InBounds(int x, int y) => (uint)x < (uint)Width && (uint)y < (uint)Height;

    /// <summary>Ground cost of a cell (Blocked for cliffs/water as seen by ground units), without what a bridge deck over it makes of it.</summary>
    public void SetTerrainCost(int x, int y, byte cost)
    {
        _terrainCost[y * Width + x] = cost;
        Version++;
    }

    /// <summary>Ground cost of the terrain or the bridge deck over it, ignoring buildings (Blocked outside the map).</summary>
    public byte TerrainCost(int x, int y) => !InBounds(x, y) ? Blocked : _deck[y * Width + x] ? Normal : _terrainCost[y * Width + x];

    /// <summary>Ground cost of the terrain itself, whatever a bridge deck over it makes of it (what a world snapshot carries; Blocked outside the map).</summary>
    public byte GroundCostAt(int x, int y) => InBounds(x, y) ? _terrainCost[y * Width + x] : Blocked;

    /// <summary>Marks a cell as water: usable by hover units and ships when wholly submerged, by ground and hover units as a bank (<see cref="SetBank"/>).</summary>
    public void SetWater(int x, int y, bool water)
    {
        _water[y * Width + x] = water;
        Version++;
    }

    /// <summary>Whether any corner of the cell is under water (a bank or a wholly submerged cell).</summary>
    public bool IsWater(int x, int y) => InBounds(x, y) && _water[y * Width + x];

    /// <summary>Whether all four corners of the cell are under water.</summary>
    public bool IsSubmerged(int x, int y) => InBounds(x, y) && _water[y * Width + x] && !_bank[y * Width + x];

    public bool IsDeck(int x, int y) => InBounds(x, y) && _deck[y * Width + x];

    /// <summary>Whether only some corners of the cell are under water; the bake also marks a wholly submerged cell of the map's closed border, and any on lava, so, which closes it to hover units and ships (<see cref="TerrainBake"/>).</summary>
    public bool IsBank(int x, int y) => InBounds(x, y) && _water[y * Width + x] && _bank[y * Width + x];

    /// <summary>Gives a cell what the bake made of it, a bridge deck over it left alone. Returns whether anything changed.</summary>
    internal bool SetGround(int x, int y, TerrainBake.Ground ground)
    {
        var i = y * Width + x;
        if (_terrainCost[i] == ground.Cost && _class[i] == ground.Class && _water[i] == ground.Water && _bank[i] == ground.Bank)
            return false;
        (_terrainCost[i], _class[i], _water[i], _bank[i]) = (ground.Cost, ground.Class, ground.Water, ground.Bank);
        Version++;
        return true;
    }

    /// <summary>Marks a water cell as a bank (partly dry): its ground cost counts for ground and hover units, ships keep off it.</summary>
    public void SetBank(int x, int y, bool bank)
    {
        if (!InBounds(x, y))
            return;
        _bank[y * Width + x] = bank;
        Version++;
    }

    /// <summary>
    /// Takes over a cell's ground from another grid of the same size: its cost, water, bank and bridge deck, not what occupies it.
    /// The terrain's steps are taken over apart (<see cref="CopySteps"/>); those the deck changes follow it here.
    /// </summary>
    internal void CopyGround(NavGrid from, int x, int y)
    {
        var i = y * Width + x;
        var deckChanged = _deck[i] != from._deck[i] || _deckHeight[i] != from._deckHeight[i] || _deckEnd[i] != from._deckEnd[i];
        if (!deckChanged && _terrainCost[i] == from._terrainCost[i] && _water[i] == from._water[i] && _bank[i] == from._bank[i])
            return;
        (_terrainCost[i], _water[i], _bank[i]) = (from._terrainCost[i], from._water[i], from._bank[i]);
        Version++;
        if (deckChanged)
            SetDeck(x, y, from._deck[i], from._deckHeight[i], from._deckEnd[i]);
    }

    /// <summary>
    /// Marks cells as occupied/freed by a building footprint, a wall or a laser beam (reference counted). A cell that nothing blocks
    /// any more loses its open corners; a building that goes away while something else still blocks the cell clears its own
    /// (<see cref="SetOpenCorners"/>).
    /// </summary>
    public void Occupy(int x, int y, bool occupied)
    {
        if (InBounds(x, y))
        {
            _occupancy[y * Width + x] += occupied ? 1 : -1;
            if (!occupied && _occupancy[y * Width + x] <= 0 && _openCorners[y * Width + x] != 0)
            {
                _openCorners[y * Width + x] = 0;
                _openCornerCells--;
            }

            Version++;
        }
    }

    public bool IsOccupied(int x, int y) => InBounds(x, y) && _occupancy[y * Width + x] > 0;

    /// <summary>How many buildings, walls and beams occupy the cell now (the count <see cref="Occupy"/> keeps; 0 outside the map).</summary>
    public int OccupancyCount(int x, int y) => InBounds(x, y) ? _occupancy[y * Width + x] : 0;

    /// <summary>Ground movement cost of entering the cell, or 0 if it cannot be entered.</summary>
    public byte Cost(int x, int y) =>
        !InBounds(x, y) || _occupancy[y * Width + x] > 0 ? Blocked : _deck[y * Width + x] ? Normal : _terrainCost[y * Width + x];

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
                return _water[i] && !_bank[i] && !_deck[i] && _occupancy[i] == 0 ? Normal : Blocked;
            case MovementClass.Hover:
                if (_occupancy[i] > 0)
                    return Blocked;
                return _deck[i] || (_water[i] && !_bank[i]) ? Normal : _terrainCost[i];
            default:
                return Cost(x, y);
        }
    }

    public bool IsPassable(int x, int y) => Cost(x, y) != Blocked;

    public bool IsPassable(int x, int y, MovementClass movement) => Cost(x, y, movement) != Blocked;
}
