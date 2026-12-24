namespace Earth2150.Simulation.Navigation;

/// <summary>
/// The passability of a level's surface as the original bakes it (issue #108; Earth2150.exe 0x6ABD00 classes, 0x6AEC60 steps;
/// docs/roadmap/simulation.md, "Passability"): from the vertex heights, water levels and materials, the class of every cell and which
/// steps between neighbouring cells are open. One set of integer rules for a level that loads and for every later change of its ground.
/// <list type="bullet">
/// <item>Closed cells: a spread of the corners above <see cref="SpreadLimit"/>; a twist above <see cref="TwistLimit"/>; four corners of
/// cliff rock; the map's border, <c>x &lt;= margin</c> and <c>x &gt;= vertices − margin − 1</c> (y alike), except its innermost column
/// in the east and row in the south where a cell is wholly under water. A wholly submerged cell is open whatever its bed looks like; one
/// partly under water is a bank and follows the rules of dry cells. On lava every bank and every wholly submerged cell is closed, to
/// hover units and ships too (a closed bank, as in the border), so only a deck crosses it.</item>
/// <item>Closed steps: between dry cells and banks a bend of the vertex line along the step (<see cref="BendLimit"/>, the difference of
/// its two rises), whatever the cells beside a diagonal are. A wholly submerged cell opens the steps it holds
/// (<see cref="NavGrid.StepsAt"/>); one held by a bank towards it follows the bend and the bed's own spread, twist and rock.</item>
/// </list>
/// Everything is worked out from the terrain alone, so baking a part gives what baking the whole map gives (the original's partial bakes
/// differ at the edge of their rectangle). Named differences: the original lets cells beside higher closed ground take the slope class
/// (speed only), and opens banks in the border's innermost column and row to hover units.
/// </summary>
public static class TerrainBake
{
    /// <summary>Largest spread of an open cell's corners (highest minus lowest, raw 8.8 units; 0x749424).</summary>
    public const int SpreadLimit = 179;
    /// <summary>Largest twist of an open cell (0x749420).</summary>
    public const int TwistLimit = 160;
    /// <summary>Largest bend of an open step between dry cells or banks (0x749418 straight, 0x74941C diagonal).</summary>
    public const int BendLimit = 160;
    /// <summary>Spread from which a cell of soil is of the slope class (the movement delays' sand speeds; above 93, 0x749428).</summary>
    public const int SlopeClassLimit = 94;
    /// <summary>Smallest depth of all four corners of a cell of the deep water class (0x74942C).</summary>
    public const int DeepWaterDepth = 256;
    /// <summary>Spread from which a cell is passable but avoided by the searches (0.66 cells) [port].</summary>
    public const int SteepSlope = 169;
    /// <summary>Ground cost of such cells (<see cref="NavGrid.Normal"/> is 10) [port].</summary>
    public const byte SteepCost = 16;

    /// <summary>What the bake makes of a cell.</summary>
    internal readonly record struct Ground(byte Cost, byte Class, bool Water, bool Bank);

    /// <summary>A grid of a terrain's cells, baked.</summary>
    public static NavGrid CreateGrid(TerrainHeights heights)
    {
        var nav = new NavGrid(heights.VerticesX - 1, heights.VerticesY - 1);
        Bake(heights, nav);
        return nav;
    }

    /// <summary>Bakes the whole grid, bridge decks left alone. The grid holds terrain steps from then on.</summary>
    public static void Bake(TerrainHeights heights, NavGrid nav)
    {
        nav.EnableSteps();
        for (var y = 0; y < nav.Height; y++)
        {
            for (var x = 0; x < nav.Width; x++)
                nav.SetGround(x, y, CellGround(heights, x, y));
        }

        for (var y = 0; y < nav.Height; y++)
        {
            for (var x = 0; x < nav.Width; x++)
                nav.SetGroundSteps(x, y, Steps(heights, x, y));
        }
    }

    /// <summary>Whether a cell lies in the closed border of the map (its innermost submerged cells in the east and south included).</summary>
    public static bool InBorder(TerrainHeights heights, int x, int y) =>
        heights.Margin >= 0 && (x <= heights.Margin || y <= heights.Margin || x >= heights.VerticesX - heights.Margin - 1 || y >= heights.VerticesY - heights.Margin - 1);

    /// <summary>The class, cost and water of a cell.</summary>
    internal static Ground CellGround(TerrainHeights h, int x, int y)
    {
        var wet = WetCorners(h, x, y);
        var border = InBorder(h, x, y);
        if (wet == 4)
        {
            // The water pass (0x6AEC60) reaches one column and one row into the border in the east and south. On lava it closes every
            // submerged cell, so nothing but a deck crosses it.
            var open = !h.Lava && (!border || (x > h.Margin && y > h.Margin && x < h.VerticesX - h.Margin && y < h.VerticesY - h.Margin));
            var depth = System.Math.Min(System.Math.Min(Depth(h, x, y), Depth(h, x + 1, y)), System.Math.Min(Depth(h, x, y + 1), Depth(h, x + 1, y + 1)));
            // A closed cell is closed to hover units and ships too: a bank of blocked ground, which neither enters.
            return open ? new Ground(NavGrid.Blocked, depth < DeepWaterDepth ? NavGrid.ClassWater : NavGrid.ClassDeepWater, true, false)
                : new Ground(NavGrid.Blocked, depth < DeepWaterDepth ? NavGrid.ClassWater : NavGrid.ClassDeepWater, true, true);
        }

        var closed = border || Closed(h, x, y) || (wet > 0 && h.Lava);
        var slope = h.Slope(x, y);
        var cost = closed ? NavGrid.Blocked : slope >= SteepSlope ? SteepCost : NavGrid.Normal;
        if (wet > 0)
            return new Ground(cost, NavGrid.ClassBank, true, true);
        // A slope turns every ground but sand into its class; the sand keeps the same speeds.
        var sand = IsSand(h.MaterialAt(x, y), h.MaterialAt(x + 1, y), h.MaterialAt(x + 1, y + 1), h.MaterialAt(x, y + 1));
        return new Ground(cost, sand ? NavGrid.ClassSand : slope >= SlopeClassLimit ? NavGrid.ClassSlope : NavGrid.ClassSoil, false, false);
    }

    /// <summary>The steps a cell holds (<see cref="NavGrid.StepNorth"/>, west, north-west, north-east).</summary>
    internal static byte Steps(TerrainHeights h, int x, int y)
    {
        var from = KindOf(h, x, y);
        if (from == Kind.Closed)
            return 0;
        var steps = 0;
        if (StepOpen(h, from, x, y, 0, -1))
            steps |= NavGrid.StepNorth;
        if (StepOpen(h, from, x, y, -1, 0))
            steps |= NavGrid.StepWest;
        if (StepOpen(h, from, x, y, -1, -1))
            steps |= NavGrid.StepNorthWest;
        if (StepOpen(h, from, x, y, 1, -1))
            steps |= NavGrid.StepNorthEast;
        return (byte)steps;
    }

    private enum Kind : byte
    {
        Closed,
        Land, // dry or bank
        Submerged,
    }

    private static Kind KindOf(TerrainHeights h, int x, int y)
    {
        if ((uint)x >= (uint)(h.VerticesX - 1) || (uint)y >= (uint)(h.VerticesY - 1))
            return Kind.Closed;
        var ground = CellGround(h, x, y);
        return ground.Water && !ground.Bank ? Kind.Submerged : ground.Cost == NavGrid.Blocked ? Kind.Closed : Kind.Land;
    }

    private static bool StepOpen(TerrainHeights h, Kind from, int x, int y, int dx, int dy)
    {
        var to = KindOf(h, x + dx, y + dy);
        if (to == Kind.Closed)
            return false;
        if (from == Kind.Submerged)
            return true; // there are none on lava: its submerged cells are closed (CellGround)
        // Towards water the land rules see the lake's bed; a border cell has no land steps at all.
        if (to == Kind.Submerged && (InBorder(h, x + dx, y + dy) || Closed(h, x + dx, y + dy)))
            return false;
        return System.Math.Abs(Bend(h, x, y, dx, dy)) <= BendLimit;
    }

    /// <summary>
    /// The bend of a step: the rise over the neighbour's side of the vertex line less the rise over the cell's own. The lines, from the
    /// neighbour's far vertex to the cell's: north and west along the cell's western and northern edge, the diagonals across it.
    /// </summary>
    private static int Bend(TerrainHeights h, int x, int y, int dx, int dy)
    {
        var (near, last) = (dx, dy) switch
        {
            (0, _) => (h[x, y], h[x, y + 1]),
            (_, 0) => (h[x, y], h[x + 1, y]),
            ( < 0, _) => (h[x, y], h[x + 1, y + 1]),
            _ => (h[x + 1, y], h[x, y + 1]),
        };
        var far = dx > 0 ? h[x + 2, y - 1] : h[x + dx, y + dy];
        return (near - far) - (last - near);
    }

    /// <summary>Whether the ground of a cell is closed by its own shape or by cliff rock, wherever it lies and whatever stands over it.</summary>
    private static bool Closed(TerrainHeights h, int x, int y)
    {
        int c0 = h[x, y], c1 = h[x + 1, y], c2 = h[x + 1, y + 1], c3 = h[x, y + 1];
        return !CornersFit(c0, c1, c2, c3) ||
            (h.MaterialAt(x, y) == TerrainHeights.MaterialRock && h.MaterialAt(x + 1, y) == TerrainHeights.MaterialRock &&
             h.MaterialAt(x + 1, y + 1) == TerrainHeights.MaterialRock && h.MaterialAt(x, y + 1) == TerrainHeights.MaterialRock);
    }

    /// <summary>
    /// Whether a cell's corners, in ring order (x, y), (x+1, y), (x+1, y+1), (x, y+1), leave it open: the spread at most
    /// <see cref="SpreadLimit"/> and the twist over the diagonal the corners' pattern picks at most <see cref="TwistLimit"/>
    /// (Earth2150.exe 0x6AF180, which tests a site's service cells with it, and the bake's own 0x6ABD00 and 0x6AEC60).
    /// </summary>
    public static bool CornersFit(int c0, int c1, int c2, int c3)
    {
        // In long: the method is public, so the sums can not overflow however large the inputs.
        long min = System.Math.Min(System.Math.Min(c0, c1), System.Math.Min(c2, c3));
        long max = System.Math.Max(System.Math.Max(c0, c1), System.Math.Max(c2, c3));
        if (max - min > SpreadLimit)
            return false;
        var low = 0;
        if (System.Math.Abs(c0 - min) <= System.Math.Abs(c0 - max))
            low |= 1;
        if (System.Math.Abs(c1 - min) <= System.Math.Abs(c1 - max))
            low |= 2;
        if (System.Math.Abs(c2 - min) <= System.Math.Abs(c2 - max))
            low |= 4;
        if (System.Math.Abs(c3 - min) <= System.Math.Abs(c3 - max))
            low |= 8;
        var diagonal = low switch
        {
            1 or 3 or 4 or 6 or 9 or 11 or 12 or 14 => 3,
            5 or 10 => 2,
            _ => 1,
        };
        long a0 = c0, a1 = c1, a2 = c2, a3 = c3;
        var twist = (diagonal & 2) != 0 ? a1 + a3 - 2 * ((a0 + a2) >> 1) : a0 + a2 - 2 * ((a1 + a3) >> 1);
        return System.Math.Abs(twist) <= TwistLimit;
    }

    /// <summary>
    /// Whether four corner materials make a cell of sand: the most frequent one is 5 or 6 (0x6ABBD0). Two corners of one material are
    /// not enough by themselves: the runner-up (the last of the next most frequent ones) wins with them, the lower number of the
    /// two when it is at most 2, else the higher.
    /// </summary>
    internal static bool IsSand(int m0, int m1, int m2, int m3)
    {
        int Count(int m) => (m0 == m ? 1 : 0) + (m1 == m ? 1 : 0) + (m2 == m ? 1 : 0) + (m3 == m ? 1 : 0);
        var top = 0;
        for (var m = 1; m < 8; m++)
        {
            if (Count(m) > Count(top))
                top = m;
        }

        if (Count(top) == 2)
        {
            var next = 0;
            for (var m = 1; m < 8; m++)
            {
                if (m != top && Count(m) >= Count(next))
                    next = m;
            }

            var low = System.Math.Min(top, next);
            top = low <= 2 ? low : System.Math.Max(top, next);
        }

        return top is 5 or 6;
    }

    private static int WetCorners(TerrainHeights h, int x, int y) =>
        (h.IsWet(x, y) ? 1 : 0) + (h.IsWet(x + 1, y) ? 1 : 0) + (h.IsWet(x, y + 1) ? 1 : 0) + (h.IsWet(x + 1, y + 1) ? 1 : 0);

    private static int Depth(TerrainHeights h, int x, int y) => h.WaterAt(x, y) - h[x, y];
}
