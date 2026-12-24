namespace Earth2150.Simulation.Navigation;

/// <summary>
/// The steps between cells the terrain leaves open (issue #108). As in the original, a pair of neighbouring cells shares one bit,
/// held by the southern cell of the two (the eastern one of a west–east pair; the step test 0x4B3C20 of Earth2150.exe), so a step is
/// open both ways or closed both ways. <see cref="TerrainBake"/> sets the bits of the ground (<see cref="SetGroundSteps"/>); bridge
/// decks have steps of their own laid over them (0x4BE560, 0x4C0710): along the deck between pieces at the same height, diagonally
/// only inside a 2 × 2 block of such pieces, and one straight step outwards at an end piece. Every other step to, from or past a deck
/// is closed. The bits in force are worked out again from the ground and the decks wherever one of the two changes, so their order
/// does not matter.
/// </summary>
public sealed partial class NavGrid
{
    /// <summary>The bits a cell holds: the steps to its northern, western, north-western and north-eastern neighbour.</summary>
    public const byte StepNorth = 1, StepWest = 2, StepNorthWest = 4, StepNorthEast = 8, AllSteps = 15;

    /// <summary>The directions of <see cref="OpenSteps"/>, in the order the pathfinders visit them: E, W, S, N, SE, SW, NE, NW.</summary>
    internal const int East = 1, West = 2, South = 4, North = 8, SouthEast = 16, SouthWest = 32, NorthEast = 64, NorthWest = 128, Straight = 15;

    /// <summary>The way out of a bridge's end piece (the original's field +112, the MIS record's part); a span has none.</summary>
    public const int EndNone = -1, EndNorth = 0, EndSouth = 1, EndWest = 2, EndEast = 3;

    private readonly int[] _deckHeight;
    private readonly sbyte[] _deckEnd;
    private int _deckCells;
    private byte[]? _groundSteps; // as the terrain gives them
    private byte[]? _steps;       // with the decks laid over them

    /// <summary>Whether the grid holds terrain steps (a baked surface); without them a diagonal beside a closed cell is closed.</summary>
    public bool HasSteps => _steps != null;

    /// <summary>Gives the grid terrain steps, all open until they are set.</summary>
    internal void EnableSteps()
    {
        if (_steps != null)
            return;
        _groundSteps = new byte[Width * Height];
        Array.Fill(_groundSteps, AllSteps);
        _steps = new byte[Width * Height];
        StampSteps(0, 0, Width - 1, Height - 1);
        Version++;
    }

    /// <summary>The steps the terrain gives the cell (its four bits), whatever a bridge makes of them (what a world snapshot carries); all open without steps.</summary>
    public byte GroundStepsAt(int x, int y) => InBounds(x, y) && _groundSteps != null ? _groundSteps[y * Width + x] : AllSteps;

    /// <summary>The steps in force the cell holds (its four bits), bridges included; all open without steps, none outside the map.</summary>
    public byte StepsAt(int x, int y) => !InBounds(x, y) ? (byte)0 : _steps != null ? _steps[y * Width + x] : AllSteps;

    /// <summary>Sets the steps the terrain gives a cell. Returns the bits in force that this closed.</summary>
    internal byte SetGroundSteps(int x, int y, byte steps)
    {
        if (_groundSteps == null || _steps == null)
            throw new InvalidOperationException("The grid has no terrain steps (EnableSteps).");
        var i = y * Width + x;
        if (_groundSteps[i] == steps)
            return 0;
        _groundSteps[i] = steps;
        var before = _steps[i];
        StampSteps(x, y, x, y);
        return (byte)(before & ~_steps[i]);
    }

    /// <summary>Takes over the ground steps given in <paramref name="bits"/> from another grid of the same size (both need steps; nothing without).</summary>
    internal void CopySteps(NavGrid from, int x, int y, int bits)
    {
        if (_groundSteps == null || from._groundSteps == null)
            return;
        var i = y * Width + x;
        SetGroundSteps(x, y, (byte)((_groundSteps[i] & ~bits) | (from._groundSteps[i] & bits)));
    }

    /// <summary>
    /// Marks a cell as carrying a bridge deck or none: ground and hover units drive on it, ships cannot pass under it.
    /// <paramref name="height"/>: the deck's, in raw 8.8 units; <paramref name="end"/>: the way out of an end piece
    /// (<see cref="EndNorth"/> …), which stays open whatever lies there.
    /// </summary>
    public void SetDeck(int x, int y, bool deck, int height = 0, int end = EndNone)
    {
        if (!InBounds(x, y))
            return;
        var i = y * Width + x;
        if (_deck[i] != deck)
            _deckCells += deck ? 1 : -1;
        _deck[i] = deck;
        _deckHeight[i] = deck ? height : 0;
        _deckEnd[i] = (sbyte)(deck && end is >= EndNorth and <= EndEast ? end : EndNone);
        // The steps a deck decides: those of the cell, and the ones passing it diagonally.
        StampSteps(x - 1, y - 1, x + 1, y + 1);
        Version++;
    }

    /// <summary>The height of the deck over the cell (raw 8.8 units), 0 without one.</summary>
    public int DeckHeightAt(int x, int y) => InBounds(x, y) ? _deckHeight[y * Width + x] : 0;

    /// <summary>
    /// Whether the terrain and the bridges leave the step from (<paramref name="x"/>, <paramref name="y"/>) to its neighbour at
    /// (<paramref name="dx"/>, <paramref name="dy"/>) open, whatever the two cells are; true in a grid without steps.
    /// </summary>
    public bool StepOpen(int x, int y, int dx, int dy)
    {
        if (_steps == null)
            return true;
        if (dy > 0 || (dy == 0 && dx > 0))
            (x, y, dx, dy) = (x + dx, y + dy, -dx, -dy); // the other cell holds the bit
        return InBounds(x, y) && (_steps[y * Width + x] & StepBit(dx, dy)) != 0;
    }

    /// <summary>The bit of the step from the cell holding it by (<paramref name="dx"/>, <paramref name="dy"/>).</summary>
    private static int StepBit(int dx, int dy) => dy == 0 ? StepWest : dx == 0 ? StepNorth : dx < 0 ? StepNorthWest : StepNorthEast;

    /// <summary>
    /// The pathfinders' step rule for a unit of the class: the neighbour is passable and the step to it open: by the terrain's step and
    /// past buildings beside a diagonal only where their mesh keeps the corner open; in a grid without steps a diagonal needs both
    /// cells beside it open or such a corner. The original tests the same two things (0x4B3C20: a building closes the diagonals
    /// past it when it stamps its cells).
    /// </summary>
    public bool CanStep(int x, int y, int dx, int dy, MovementClass movement)
    {
        if (!IsPassable(x + dx, y + dy, movement))
            return false;
        if (movement == MovementClass.Air)
            return true;
        if (_steps != null)
            return StepOpen(x, y, dx, dy) && (dx == 0 || dy == 0 || SidesOpen(x, y, dx, dy));
        if (dx == 0 || dy == 0)
            return true;
        bool horizontalBlocked = !IsPassable(x + dx, y, movement), verticalBlocked = !IsPassable(x, y + dy, movement);
        return (!horizontalBlocked && !verticalBlocked) || (HasOpenCorners && OpenCornerDiagonal(x, y, dx, dy, horizontalBlocked, verticalBlocked));
    }

    /// <summary>Whether nothing standing on the two cells beside a diagonal step closes it.</summary>
    private bool SidesOpen(int x, int y, int dx, int dy) =>
        (OccupancyCount(x + dx, y) <= 0 || CornerOpen(x + dx, y, HorizontalSideCorner(dx, dy))) &&
        (OccupancyCount(x, y + dy) <= 0 || CornerOpen(x, y + dy, VerticalSideCorner(dx, dy)));

    /// <summary>
    /// <see cref="CanStep"/> in all eight directions at once, as a mask of <see cref="East"/> …, from the costs of a movement class
    /// (<see cref="FillCosts"/>): the inner loop of the pathfinders and their regions. <paramref name="terrain"/> false: without the
    /// terrain's steps (aircraft).
    /// </summary>
    internal int OpenSteps(byte[] cost, int i, int x, int y, bool terrain)
    {
        var width = Width;
        bool east = x + 1 < width, west = x > 0, south = y + 1 < Height, north = y > 0;
        bool openE = east && cost[i + 1] != Blocked, openW = west && cost[i - 1] != Blocked;
        bool openS = south && cost[i + width] != Blocked, openN = north && cost[i - width] != Blocked;
        var mask = 0;
        if (!terrain || _steps is not { } steps)
        {
            mask = (openE ? East : 0) | (openW ? West : 0) | (openS ? South : 0) | (openN ? North : 0);
            // Diagonals need both orthogonal cells passable (no corner cutting), except past the corner of a building whose mesh keeps it open.
            var corners = HasOpenCorners;
            if (east && south && cost[i + width + 1] != Blocked && ((openE && openS) || (corners && OpenCornerDiagonal(x, y, 1, 1, !openE, !openS))))
                mask |= SouthEast;
            if (west && south && cost[i + width - 1] != Blocked && ((openW && openS) || (corners && OpenCornerDiagonal(x, y, -1, 1, !openW, !openS))))
                mask |= SouthWest;
            if (east && north && cost[i - width + 1] != Blocked && ((openE && openN) || (corners && OpenCornerDiagonal(x, y, 1, -1, !openE, !openN))))
                mask |= NorthEast;
            if (west && north && cost[i - width - 1] != Blocked && ((openW && openN) || (corners && OpenCornerDiagonal(x, y, -1, -1, !openW, !openN))))
                mask |= NorthWest;
            return mask;
        }

        int own = steps[i];
        if (openE && (steps[i + 1] & StepWest) != 0)
            mask |= East;
        if (openW && (own & StepWest) != 0)
            mask |= West;
        if (openS && (steps[i + width] & StepNorth) != 0)
            mask |= South;
        if (openN && (own & StepNorth) != 0)
            mask |= North;
        // A diagonal passes closed terrain; only what stands on a cell beside it can close it.
        if (east && south && cost[i + width + 1] != Blocked && (steps[i + width + 1] & StepNorthWest) != 0 && ((openE && openS) || SidesOpen(x, y, 1, 1)))
            mask |= SouthEast;
        if (west && south && cost[i + width - 1] != Blocked && (steps[i + width - 1] & StepNorthEast) != 0 && ((openW && openS) || SidesOpen(x, y, -1, 1)))
            mask |= SouthWest;
        if (east && north && cost[i - width + 1] != Blocked && (own & StepNorthEast) != 0 && ((openE && openN) || SidesOpen(x, y, 1, -1)))
            mask |= NorthEast;
        if (west && north && cost[i - width - 1] != Blocked && (own & StepNorthWest) != 0 && ((openW && openN) || SidesOpen(x, y, -1, -1)))
            mask |= NorthWest;
        return mask;
    }

    /// <summary>The passable straight neighbours of a cell as a mask of <see cref="East"/> …, whatever the terrain's steps say.</summary>
    internal int OpenStraight(byte[] cost, int i, int x, int y) =>
        (x + 1 < Width && cost[i + 1] != Blocked ? East : 0) | (x > 0 && cost[i - 1] != Blocked ? West : 0) |
        (y + 1 < Height && cost[i + Width] != Blocked ? South : 0) | (y > 0 && cost[i - Width] != Blocked ? North : 0);

    /// <summary>Works out the steps in force again for the bits the cells of a rectangle hold (inclusive, cut to the map).</summary>
    private void StampSteps(int x0, int y0, int x1, int y1)
    {
        if (_steps == null || _groundSteps == null)
            return;
        var changed = false;
        for (var y = System.Math.Max(y0, 0); y <= System.Math.Min(y1, Height - 1); y++)
        {
            for (var x = System.Math.Max(x0, 0); x <= System.Math.Min(x1, Width - 1); x++)
            {
                var i = y * Width + x;
                int steps = _groundSteps[i];
                if (y == 0)
                    steps &= StepWest;
                if (x == 0)
                    steps &= ~(StepWest | StepNorthWest);
                if (x == Width - 1)
                    steps &= ~StepNorthEast;
                if (_deckCells > 0)
                    steps = OverDecks(i, x, y, steps);
                if (_steps[i] == steps)
                    continue;
                _steps[i] = (byte)steps;
                changed = true;
            }
        }

        if (changed)
            Version++;
    }

    private int OverDecks(int i, int x, int y, int steps)
    {
        if (y > 0)
            steps = Straighten(steps, StepNorth, i, i - Width, EndNorth, EndSouth);
        if (x > 0)
            steps = Straighten(steps, StepWest, i, i - 1, EndWest, EndEast);
        if (y > 0 && x > 0)
            steps = Diagonal(steps, StepNorthWest, i, i - Width - 1, i - 1, i - Width);
        if (y > 0 && x < Width - 1)
            steps = Diagonal(steps, StepNorthEast, i, i - Width + 1, i + 1, i - Width);
        return steps;
    }

    /// <summary>
    /// A straight step with a deck at either end: open along pieces of one height and out of an end piece. Where an end piece meets a
    /// deck of another height the original keeps what was stamped last; here the end's way out stays open.
    /// </summary>
    private int Straighten(int steps, int bit, int a, int b, int outOfA, int outOfB)
    {
        if (!_deck[a] && !_deck[b])
            return steps;
        var open = (_deck[a] && _deck[b] && _deckHeight[a] == _deckHeight[b]) || (_deck[a] && _deckEnd[a] == outOfA) || (_deck[b] && _deckEnd[b] == outOfB);
        return open ? steps | bit : steps & ~bit;
    }

    /// <summary>A diagonal step with a deck in its 2 × 2 block: open only when all four cells are decks at one height.</summary>
    private int Diagonal(int steps, int bit, int a, int b, int c, int d)
    {
        if (!_deck[a] && !_deck[b] && !_deck[c] && !_deck[d])
            return steps;
        var height = _deckHeight[a];
        var open = _deck[a] && _deck[b] && _deck[c] && _deck[d] && _deckHeight[b] == height && _deckHeight[c] == height && _deckHeight[d] == height;
        return open ? steps | bit : steps & ~bit;
    }
}
