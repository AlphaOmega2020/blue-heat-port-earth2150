using Earth2150.Simulation;
using Earth2150.Simulation.Navigation;

namespace Earth2150.UI;

/// <summary>
/// Which arrows of the original's edge grid a cell shows (UI.EdgeGridOverlay). The original draws two quads on every cell with
/// frames of Textures\Arrows.tex, the frame being a mask of four open edges (Earth2150.exe 0x612F30, 0x615A90 surface, 0x60D7A0
/// underground): the first quad as the texture lies, from the cell's own edge bits (bit 1 north, 2 west, 4 north-west, 8 north-east:
/// frame 1 draws a line from the centre to the north edge); the second turned by 180°, from the neighbours' bits that are the cell's
/// south, east, south-east and south-west edges. Here an arrow is a step a ground unit standing on the cell can take, by the
/// simulation's own rule (<see cref="SimWorld.CanStepTo"/>), so the grid shows what the units obey.
/// <para>The rule is read from one value a cell (<see cref="Seen"/>): known, open to a ground unit, a bridge deck, closed by its terrain
/// alone, the corners a diagonal step may pass while the cell is occupied, and the steps closed by the terrain or a bridge. Without the fog of war it is the live grid's; with it, the player's copy
/// (<see cref="EdgeGridMemory"/>): what each cell showed when the player last had it in sight, a port decision (the original reads the
/// live grid on all ground the camera shows and only darkens unexplored ground with the terrain). A cell the player never saw is
/// unknown: it draws nothing, no step goes into it, and no diagonal passes beside it; a step whose cells the player never saw at one
/// time is unknown too and not drawn (<see cref="EdgeGridMemory"/>). Where every cell is known from the live grid
/// the arrow from a cell a ground unit can stand on is exactly <see cref="SimWorld.CanStepTo"/> (a cell no ground unit can stand on
/// draws nothing). Pure: no Godot.</para>
/// </summary>
public static class EdgeGridMasks
{
    /// <summary>A cell's value (<see cref="Seen"/>): the cell is known (seen at least once, or read from the live grid).</summary>
    public const ushort Known = 1;

    /// <summary>A cell's value: a ground unit may stand on it (terrain not blocked, nothing occupying it).</summary>
    public const ushort Open = 2;

    /// <summary>A cell's value: a bridge deck lies over it (the quads lie flat at the deck's height).</summary>
    public const ushort Deck = 4;

    /// <summary>
    /// A cell's value: closed by its terrain with nothing on it, in a grid with terrain steps. Such a cell closes no diagonal past it
    /// (<see cref="NavGrid.CanStep"/>); a cell something occupies does, and in a grid without steps (the tunnels) every closed one.
    /// </summary>
    public const ushort Rock = 8;

    /// <summary>
    /// A cell's value, bits 8 to 11: the steps the cell holds (<see cref="NavGrid.StepNorth"/> …, shifted by <see cref="ClosedShift"/>) that
    /// the terrain or a bridge closes, or, in the player's copy, that the player never saw whole. None in a grid without steps.
    /// </summary>
    public const ushort ClosedSteps = NavGrid.AllSteps << ClosedShift;

    /// <summary>Where <see cref="ClosedSteps"/> begins.</summary>
    public const int ClosedShift = 8;

    /// <summary>
    /// Works out the laser beams the player does not see, for the cells of <paramref name="layer"/> (cleared first; one byte a cell,
    /// row-major, the <paramref name="nav"/> grid's size, no allocation): the cells of every active laser link whose TowerA (the tower
    /// whose model draws the beams) is not on the player's screen, one count per link (each adds one to the cell's occupancy,
    /// saturating at 255); the beam cells are occupied but belong to neither tower's footprint, so sight of the cell does not show
    /// them. A tower is on the screen when it is in sight or remembered (a building seen before stays drawn, and its model draws a
    /// beam as it is whenever a cell under it is in sight, the only cells the copy reads: LaserTowerModel.InSight):
    /// <paramref name="towerShown"/> says so by the unit's id (the presentation's own answer, SimulationView.IsShownOnItsLayer: not
    /// changed by the layer in view), and asks it of TowerB too, because the model draws a beam only while the tower's own view is placed
    /// and the partner's is placed and shown to the player watched, in sight or remembered (LaserTowerModel: no beam is drawn to a
    /// partner not shown);
    /// without it the tower counts as seen when <see cref="SimWorld.IsVisibleTo"/>, the test the fog's view
    /// shows a live tower by (pure tests). Read by <see cref="Seen"/> as a share of the cell's occupancy.
    /// </summary>
    public static void MarkHiddenBeams(SimWorld world, NavGrid nav, int layer, int player, Span<byte> beams, Func<int, bool>? towerShown = null)
    {
        beams.Clear();
        var links = world.LaserLinks;
        for (var i = 0; i < links.Count; i++)
        {
            var link = links[i];
            if (!link.Active || world.Find(link.TowerA) is not { } tower || tower.Layer != layer ||
                (towerShown != null ? towerShown(tower.Id) && towerShown(link.TowerB) : world.IsVisibleTo(player, tower)))
                continue;
            var cells = link.Cells;
            for (var c = 0; c < cells.Count; c++)
            {
                var (x, y) = cells[c];
                if (!nav.InBounds(x, y))
                    continue;
                ref var count = ref beams[y * nav.Width + x];
                if (count != byte.MaxValue) // 255 beams over one cell cannot happen; saturate rather than wrap
                    count++;
            }
        }
    }

    /// <summary>
    /// What the cell shows now, as one value: <see cref="Known"/>; <see cref="Open"/> when a ground unit may stand on it
    /// (<see cref="NavGrid.IsPassable(int, int, MovementClass)"/> for the ground: terrain not blocked and nothing occupying it), with the
    /// share of the beams the player does not see (<paramref name="hiddenBeams"/>, <see cref="MarkHiddenBeams"/>; empty: none) taken
    /// off the occupancy, so a building, a wall or a beam in view still closes it and a hidden beam alone does not; <see cref="Deck"/>;
    /// <see cref="Rock"/>; <see cref="ClosedSteps"/>; and in bits 4 to 7 the corners marked open on it (<see cref="NavGrid.OpenCorners"/>), as the simulation counts them: only on
    /// an occupied cell. The hidden beams need no share here: the marks are a building's and go with it (<c>SimWorld.ReleaseFootprint</c>),
    /// so a cell only a beam blocks has none. 0 outside the map.
    /// </summary>
    public static ushort Seen(NavGrid nav, int x, int y, ReadOnlySpan<byte> hiddenBeams = default)
    {
        if (!nav.InBounds(x, y))
            return 0;
        var occupancy = nav.OccupancyCount(x, y) - (hiddenBeams.IsEmpty ? 0 : hiddenBeams[y * nav.Width + x]);
        int cell = Known;
        if (occupancy <= 0)
            cell |= nav.TerrainCost(x, y) != NavGrid.Blocked ? Open : nav.HasSteps ? Rock : 0;
        if (nav.IsDeck(x, y))
            cell |= Deck;
        if (nav.IsOccupied(x, y))
            cell |= nav.OpenCorners(x, y) << 4;
        if (nav.HasSteps)
            cell |= (~nav.StepsAt(x, y) & NavGrid.AllSteps) << ClosedShift;
        return (ushort)cell;
    }

    /// <summary>The frame of the quad facing north from the live grid: bit 1 north, 2 west, 4 north-west, 8 north-east open; 0 draws nothing.</summary>
    public static int North(NavGrid nav, int x, int y) => North(new Cells(nav), x, y);

    /// <summary>The frame of the quad turned by 180° from the live grid: bit 1 south, 2 east, 4 south-east, 8 south-west open; 0 draws nothing.</summary>
    public static int South(NavGrid nav, int x, int y) => South(new Cells(nav), x, y);

    /// <summary>The frame of the quad facing north from cells' values (<see cref="Seen"/>, row-major, <paramref name="width"/> a row: the player's copy).</summary>
    public static int North(ReadOnlySpan<ushort> cells, int width, int height, int x, int y) => North(new Cells(cells, width, height), x, y);

    /// <summary>The frame of the quad turned by 180° from cells' values (the player's copy).</summary>
    public static int South(ReadOnlySpan<ushort> cells, int width, int height, int x, int y) => South(new Cells(cells, width, height), x, y);

    private static int North(in Cells cells, int x, int y) =>
        (cells.At(x, y) & Open) == 0
            ? 0
            : Bit(cells, x, y, 0, -1, 1) | Bit(cells, x, y, -1, 0, 2) | Bit(cells, x, y, -1, -1, 4) | Bit(cells, x, y, 1, -1, 8);

    private static int South(in Cells cells, int x, int y) =>
        (cells.At(x, y) & Open) == 0
            ? 0
            : Bit(cells, x, y, 0, 1, 1) | Bit(cells, x, y, 1, 0, 2) | Bit(cells, x, y, 1, 1, 4) | Bit(cells, x, y, -1, 1, 8);

    /// <summary>
    /// The step from the standing cell (open) by (<paramref name="dx"/>, <paramref name="dy"/>), by the rule of
    /// <see cref="SimWorld.CanStepTo"/> (<see cref="NavGrid.CanStep"/>): the target is open, the step is not closed, and a diagonal passes
    /// two cells beside it that are open, closed by terrain alone (<see cref="Rock"/>), or occupied with the corner facing the step open
    /// (<see cref="NavGrid.OpenCornerDiagonal"/>, the same corners); both cells beside a diagonal must be known.
    /// </summary>
    private static int Bit(in Cells cells, int x, int y, int dx, int dy, int bit)
    {
        if ((cells.At(x + dx, y + dy) & Open) == 0)
            return 0;
        // Of a pair of cells the southern one holds the step, the eastern one on a row.
        var northward = dy < 0 || (dy == 0 && dx < 0);
        int holder = northward ? cells.At(x, y) : cells.At(x + dx, y + dy), alongX = northward ? dx : -dx;
        var held = dy == 0 ? NavGrid.StepWest : alongX == 0 ? NavGrid.StepNorth : alongX < 0 ? NavGrid.StepNorthWest : NavGrid.StepNorthEast;
        if ((holder & (held << ClosedShift)) != 0)
            return 0;
        if (dx == 0 || dy == 0)
            return bit;
        int horizontal = cells.At(x + dx, y), vertical = cells.At(x, y + dy);
        if ((horizontal & Known) == 0 || (vertical & Known) == 0)
            return 0;
        if ((horizontal & (Open | Rock)) == 0 && ((horizontal >> 4) & NavGrid.HorizontalSideCorner(dx, dy)) == 0)
            return 0;
        if ((vertical & (Open | Rock)) == 0 && ((vertical >> 4) & NavGrid.VerticalSideCorner(dx, dy)) == 0)
            return 0;
        return bit;
    }

    /// <summary>The cells' values: the live grid's (<see cref="Seen"/> without hidden beams), or a copy's; 0 (unknown) outside the map.</summary>
    private readonly ref struct Cells
    {
        private readonly NavGrid? _nav;
        private readonly ReadOnlySpan<ushort> _cells;
        private readonly int _width, _height;

        public Cells(NavGrid nav)
        {
            _nav = nav;
            _cells = default;
            _width = nav.Width;
            _height = nav.Height;
        }

        public Cells(ReadOnlySpan<ushort> cells, int width, int height)
        {
            _nav = null;
            _cells = cells;
            _width = width;
            _height = height;
        }

        public int At(int x, int y) =>
            _nav != null ? Seen(_nav, x, y)
            : (uint)x < (uint)_width && (uint)y < (uint)_height && y * _width + x < _cells.Length ? _cells[y * _width + x] : 0;
    }
}
