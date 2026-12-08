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
/// <para>With the fog of war on (the vision's visible masks given) the grid shows only what the player sees now, a port decision:
/// an arrow is drawn only when every cell the step involves (the start, the target and, for a diagonal, the two cells beside it) is
/// in sight. A cell explored but not in sight counts exactly like an unexplored one: closed, it draws nothing, and a diagonal next to
/// it is not drawn. When all of them are in sight the step is judged by the simulation's own rule (buildings, walls and fences close
/// a cell; a diagonal passes two open cells beside it, or buildings whose corner facing the step the mesh keeps open), with one
/// exception: the beams of a laser fence whose tower that draws the beam (TowerA), or the partner it aims at (TowerB), is not on
/// the player's screen, neither in sight nor remembered (the hidden beams, <see cref="MarkHiddenBeams"/>) are taken off the cell's occupancy, because a beam's cells
/// belong to neither tower's footprint, so sight of the cell does not show the beam; a building or a beam in view still closes the
/// cell, and the open corners marked on a closed cell count only while something besides the hidden beams occupies it. Without the fog (empty masks) the
/// arrow from a cell a ground unit can stand on is exactly <see cref="SimWorld.CanStepTo"/> (a cell no ground unit can stand on draws
/// nothing). Pure: no Godot.</para>
/// </summary>
public static class EdgeGridMasks
{
    /// <summary>
    /// Works out the laser beams the player does not see, for the cells of <paramref name="layer"/> (cleared first; one byte a cell,
    /// row-major, the <paramref name="nav"/> grid's size, no allocation): the cells of every active laser link whose TowerA (the tower
    /// whose model draws the beams) is not on the player's screen, one count per link (each adds one to the cell's occupancy,
    /// saturating at 255); the beam cells are occupied but belong to neither tower's footprint, so sight of the cell does not show
    /// them. A tower is on the screen when it is in sight or remembered (a building seen before stays drawn, and its model keeps
    /// drawing the live beams): <paramref name="towerShown"/> says so by the unit's id (the presentation's own answer,
    /// SimulationView.IsShown), and asks it of TowerB too, because the model draws a beam only to a partner whose view has been
    /// placed at its tower, which happens when it is first shown (LaserTowerModel: a partner never shown has no beam drawn to it);
    /// without it the tower counts as seen when <see cref="SimWorld.IsVisibleTo"/>, the test the fog's view
    /// shows a live tower by (pure tests). Read by <see cref="North"/> and <see cref="South"/> even for a cell in sight, as a share of
    /// its occupancy.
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

    /// <summary>The frame of the quad facing north: bit 1 north, 2 west, 4 north-west, 8 north-east open; 0 draws nothing.</summary>
    /// <param name="visible">The vision's visible masks (one per cell, row-major), or empty without fog.</param>
    /// <param name="player">The player whose vision counts.</param>
    /// <param name="hiddenBeams">One byte per cell (row-major): how many laser beams over it the player does not see
    /// (<see cref="MarkHiddenBeams"/>), read for cells in sight. Empty: none.</param>
    public static int North(NavGrid nav, int x, int y, ReadOnlySpan<ushort> visible = default, int player = 0, ReadOnlySpan<byte> hiddenBeams = default)
    {
        var sight = new Sight(nav, visible, player, hiddenBeams);
        return !sight.Open(x, y)
            ? 0
            : Bit(sight, x, y, 0, -1, 1) | Bit(sight, x, y, -1, 0, 2) | Bit(sight, x, y, -1, -1, 4) | Bit(sight, x, y, 1, -1, 8);
    }

    /// <summary>The frame of the quad turned by 180°: bit 1 south, 2 east, 4 south-east, 8 south-west open; 0 draws nothing.</summary>
    public static int South(NavGrid nav, int x, int y, ReadOnlySpan<ushort> visible = default, int player = 0, ReadOnlySpan<byte> hiddenBeams = default)
    {
        var sight = new Sight(nav, visible, player, hiddenBeams);
        return !sight.Open(x, y)
            ? 0
            : Bit(sight, x, y, 0, 1, 1) | Bit(sight, x, y, 1, 0, 2) | Bit(sight, x, y, 1, 1, 4) | Bit(sight, x, y, -1, 1, 8);
    }

    /// <summary>
    /// The step from the standing cell (open, in sight) by (<paramref name="dx"/>, <paramref name="dy"/>), by the rule of
    /// <see cref="SimWorld.CanStepTo"/> and its <c>DiagonalStepOpen</c> (SimWorld.Cells.cs): the target is passable and a diagonal
    /// passes two open cells beside it, or buildings whose corner facing the step the mesh keeps open
    /// (<see cref="NavGrid.OpenCornerDiagonal"/>), counted only on a cell the player sees occupied (<see cref="Sight.SeenOccupied"/>);
    /// the target and, for a diagonal, both cells beside it must be in sight.
    /// </summary>
    private static int Bit(in Sight sight, int x, int y, int dx, int dy, int bit)
    {
        if (!sight.Open(x + dx, y + dy))
            return 0;
        if (dx == 0 || dy == 0)
            return bit;
        if (!sight.InSight(x + dx, y) || !sight.InSight(x, y + dy))
            return 0;
        bool horizontalOpen = sight.Open(x + dx, y), verticalOpen = sight.Open(x, y + dy);
        if (horizontalOpen && verticalOpen)
            return bit;
        // A building's open corners stay marked while anything keeps its cell occupied, a beam too: where hidden beams are all that
        // occupies a closed cell beside the step (its terrain blocks), the player sees no building there, so no corner is open.
        if ((!horizontalOpen && !sight.SeenOccupied(x + dx, y)) || (!verticalOpen && !sight.SeenOccupied(x, y + dy)))
            return 0;
        return sight.Nav.HasOpenCorners && sight.Nav.OpenCornerDiagonal(x, y, dx, dy, !horizontalOpen, !verticalOpen) ? bit : 0;
    }

    /// <summary>What the player sees of the cells: everything without fog (empty masks).</summary>
    private readonly ref struct Sight
    {
        public readonly NavGrid Nav;
        private readonly ReadOnlySpan<ushort> _visible;
        private readonly ReadOnlySpan<byte> _beams;
        private readonly int _bit;

        public Sight(NavGrid nav, ReadOnlySpan<ushort> visible, int player, ReadOnlySpan<byte> beams)
        {
            Nav = nav;
            _visible = visible;
            _beams = beams;
            _bit = 1 << player;
        }

        /// <summary>Whether the cell is in the player's sight now (always without fog; never outside the map with it).</summary>
        public bool InSight(int x, int y) => _visible.IsEmpty || (Nav.InBounds(x, y) && (_visible[y * Nav.Width + x] & _bit) != 0);

        /// <summary>
        /// Whether a ground unit may stand on the cell as the player sees it: in sight, and <see cref="NavGrid.IsPassable(int, int, MovementClass)"/>
        /// for the ground (terrain not blocked and nothing occupying it), with the hidden beams' share taken off the occupancy.
        /// </summary>
        public bool Open(int x, int y)
        {
            if (!InSight(x, y))
                return false;
            var beams = _beams.IsEmpty || !Nav.InBounds(x, y) ? 0 : _beams[y * Nav.Width + x];
            return beams == 0
                ? Nav.IsPassable(x, y, MovementClass.Ground)
                : Nav.TerrainCost(x, y) != NavGrid.Blocked && Nav.OccupancyCount(x, y) - beams <= 0;
        }

        /// <summary>
        /// Whether the player sees something occupying the cell, so that open corners marked on it may count: no hidden beam over it, or
        /// something besides the hidden beams occupying it (a building, a wall or a beam in view).
        /// </summary>
        public bool SeenOccupied(int x, int y)
        {
            var beams = _beams.IsEmpty || !Nav.InBounds(x, y) ? 0 : _beams[y * Nav.Width + x];
            return beams == 0 || Nav.OccupancyCount(x, y) - beams > 0;
        }
    }
}
