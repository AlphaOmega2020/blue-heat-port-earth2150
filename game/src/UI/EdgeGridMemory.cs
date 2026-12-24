using Earth2150.Simulation;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Vision;

namespace Earth2150.UI;

/// <summary>
/// The player's copy of a layer's grid for the edge grid (UI.EdgeGridOverlay), a port decision: the original's grid reads the live
/// cells wherever the camera looks, so it shows what was built or destroyed under the fog (Earth2150.exe 0x612F30 reads the cell
/// array 0x8DC8A0 with no player in it; nothing in it tests sight). Here every cell the player has in sight takes what it shows now
/// (<see cref="EdgeGridMasks.Seen"/>, one value a cell, the beams the player does not see taken off its occupancy), and a cell out of
/// sight keeps what it showed when the player last saw it; a cell never seen stays unknown. A step between two cells hangs on both, and
/// a bridge beside a diagonal decides it too: it is brought up to date only while all its cells are in sight, two or, for a diagonal,
/// four, so it never tells of a change out of sight, and a step never seen whole is not drawn. It is followed all the time, shown or
/// not, so the grid knows everything the player has seen since the map was loaded in this session: the copy is not saved, and after a
/// load it starts from what the player sees then, as the presentation's remembered buildings do. A cell with a bridge deck keeps the
/// deck's height as the player last saw it too (<see cref="DeckHeights"/>): the deck is laid by the presentation for every finished
/// piece, in sight or not. Presentation only: it reads the world. Pure: no Godot.
/// </summary>
public sealed class EdgeGridMemory
{
    private ushort[] _cells = [];
    private byte[] _beams = [];
    // The deck height of every cell as last seen (NaN: no deck laid), the cells' size.
    private float[] _decks = [];
    private SimWorld? _world;
    private int _width, _height, _player = -1, _visionVersion = -1, _navVersion = -1, _shownVersion = -1, _decksVersion = -1;
    // The cells changed since the last TakeChanged (inclusive; empty while _changedX1 < _changedX0).
    private int _changedX0 = int.MaxValue, _changedY0 = int.MaxValue, _changedX1 = -1, _changedY1 = -1;

    public EdgeGridMemory(int layer) => Layer = layer;

    /// <summary>The layer whose cells it copies.</summary>
    public int Layer { get; }

    /// <summary>The player whose sight it follows, -1 before any.</summary>
    public int Player => _player;

    public int Width => _width;

    public int Height => _height;

    /// <summary>One value a cell, row-major (<see cref="EdgeGridMasks.Seen"/>; 0: never seen).</summary>
    public ReadOnlySpan<ushort> Cells => _cells;

    /// <summary>
    /// The height of the bridge deck over each cell as the player last saw it, row-major (NaN: none, or a cell not seen with its
    /// deck laid yet; only cells with <see cref="EdgeGridMasks.Deck"/> in <see cref="Cells"/> have one).
    /// </summary>
    public ReadOnlySpan<float> DeckHeights => _decks;

    /// <summary>Counts the changes of <see cref="Cells"/> (and every start over), so a reader knows when to read them again.</summary>
    public int Revision { get; private set; }

    /// <summary>The vision version the copy was last brought up to date with (QA).</summary>
    public int VisionVersion => _visionVersion;

    /// <summary>The laser beams the last refresh kept from the player's sight (<see cref="EdgeGridMasks.MarkHiddenBeams"/>), one byte a cell; empty without laser links (QA).</summary>
    public ReadOnlySpan<byte> HiddenBeams => _beams;

    /// <summary>
    /// Brings the copy up to date with what <paramref name="player"/> sees now (another player, or a grid of another size, starts it
    /// over with nothing known). It reads the cells in sight again only when the vision, the layer's grid or, with laser links on the
    /// map, what the screen shows of the units (<paramref name="shownVersion"/>, SimulationView.ShownVersion: radar detection changes
    /// it between two rebuilds of the vision) has changed, so a change out of sight changes nothing in it.
    /// <paramref name="towerShown"/> is the presentation's answer whether a unit would be on the screen if its layer were in view
    /// (SimulationView.IsShownOnItsLayer: the layer in view must not change what the copy records; <see cref="EdgeGridMasks.MarkHiddenBeams"/>).
    /// <paramref name="deckHeight"/> gives the height of the deck the presentation has laid over a cell (TerrainRenderer.DeckAt: NaN where
    /// none), asked only for cells in sight that show a deck, and <paramref name="decksVersion"/> counts the changes of the heights the
    /// presentation draws (TerrainGrid.HeightsRevision: a deck is laid a frame after the grid marks the cell), so the cells in sight are
    /// read again when it changes. A deck's height changed out of sight changes nothing in the copy. Another world starts it over too.
    /// No allocation unless the map's size changes.
    /// </summary>
    public void Follow(SimWorld world, int player, Func<int, bool>? towerShown = null, Func<int>? shownVersion = null,
        Func<int, int, float>? deckHeight = null, Func<int>? decksVersion = null)
    {
        var nav = world.NavFor(Layer);
        if (player != _player || nav.Width != _width || nav.Height != _height || !ReferenceEquals(world, _world))
            Start(world, player, nav.Width, nav.Height);

        if (!VisionGrid.IsPlayer(player))
            return;
        var vision = world.VisionFor(Layer);
        if (vision.Width != _width || vision.Height != _height)
            return; // the vision covers the layer's grid cell for cell; anything else is no sight to copy
        var links = world.LaserLinks.Count > 0;
        var shown = links && shownVersion != null ? shownVersion() : 0;
        var decksNow = decksVersion != null ? decksVersion() : 0;
        if (vision.Version == _visionVersion && nav.Version == _navVersion && shown == _shownVersion && decksNow == _decksVersion)
            return;
        (_visionVersion, _navVersion, _shownVersion, _decksVersion) = (vision.Version, nav.Version, shown, decksNow);
        ReadOnlySpan<byte> beams = default;
        if (links)
        {
            if (_beams.Length != _cells.Length)
                _beams = new byte[_cells.Length];
            EdgeGridMasks.MarkHiddenBeams(world, nav, Layer, player, _beams, towerShown);
            beams = _beams;
        }
        else
        {
            _beams.AsSpan().Clear(); // the last fence gone: no beam is hidden any more
        }

        var visible = vision.VisibleMasks;
        var bit = 1 << player;
        var changed = false;
        for (var i = 0; i < _cells.Length; i++)
        {
            if ((visible[i] & bit) == 0)
                continue;
            int x = i % _width, y = i / _width;
            var seen = EdgeGridMasks.Seen(nav, x, y, beams);
            if (nav.HasSteps)
            {
                // The steps with a cell out of sight stay as last seen, closed where that never was.
                var hidden = EdgeGridMasks.ClosedSteps & ~(SeenSteps(visible, bit, i, x, y, _width) << EdgeGridMasks.ClosedShift);
                seen = (ushort)((seen & ~hidden) | ((_cells[i] != 0 ? _cells[i] : EdgeGridMasks.ClosedSteps) & hidden));
            }

            var deck = (seen & EdgeGridMasks.Deck) != 0 && deckHeight != null ? deckHeight(x, y) : float.NaN;
            if (_cells[i] == seen && (_decks[i] == deck || (float.IsNaN(_decks[i]) && float.IsNaN(deck))))
                continue;
            _cells[i] = seen;
            _decks[i] = deck;
            MarkChanged(x, y, x, y);
            changed = true;
        }

        if (changed)
            Revision++;
    }

    /// <summary>The steps held by a cell in sight (<see cref="NavGrid.StepNorth"/> …) all of whose cells are in sight, those beside a diagonal included.</summary>
    internal static int SeenSteps(ReadOnlySpan<ushort> visible, int bit, int i, int x, int y, int width)
    {
        var west = x > 0 && (visible[i - 1] & bit) != 0;
        var steps = west ? NavGrid.StepWest : 0;
        if (y == 0 || (visible[i - width] & bit) == 0)
            return steps;
        steps |= NavGrid.StepNorth;
        if (west && (visible[i - width - 1] & bit) != 0)
            steps |= NavGrid.StepNorthWest;
        if (x + 1 < width && (visible[i + 1] & bit) != 0 && (visible[i - width + 1] & bit) != 0)
            steps |= NavGrid.StepNorthEast;
        return steps;
    }

    /// <summary>Starts the copy over for <paramref name="player"/> on a layer of this size: nothing known.</summary>
    private void Start(SimWorld? world, int player, int width, int height)
    {
        if (_cells.Length != width * height)
        {
            _cells = new ushort[width * height];
            _decks = new float[width * height];
        }
        else
        {
            _cells.AsSpan().Clear();
        }

        _decks.AsSpan().Fill(float.NaN);
        (_world, _width, _height, _player) = (world, width, height, player);
        _visionVersion = _navVersion = _shownVersion = _decksVersion = -1;
        Revision++;
        MarkChanged(0, 0, _width - 1, _height - 1);
    }

    /// <summary>
    /// Forgets everything (no player, nothing known) while the world is not the player's to look at: the load's fast-forward steps it
    /// in slices behind the loading screen (SimulationView.Hold), and a copy followed through them would depend on how many ticks each
    /// frame stepped. The next <see cref="Follow"/> starts from what the player sees then. Does nothing when nothing is followed.
    /// </summary>
    public void Forget()
    {
        if (_player >= 0)
            Start(null, -1, _width, _height);
    }

    /// <summary>The cells changed since the last call (an inclusive rectangle), or false when none did; the record starts over.</summary>
    public bool TakeChanged(out int x0, out int y0, out int x1, out int y1)
    {
        (x0, y0, x1, y1) = (_changedX0, _changedY0, _changedX1, _changedY1);
        (_changedX0, _changedY0, _changedX1, _changedY1) = (int.MaxValue, int.MaxValue, -1, -1);
        return x1 >= x0 && y1 >= y0;
    }

    private void MarkChanged(int x0, int y0, int x1, int y1)
    {
        _changedX0 = Math.Min(_changedX0, x0);
        _changedY0 = Math.Min(_changedY0, y0);
        _changedX1 = Math.Max(_changedX1, x1);
        _changedY1 = Math.Max(_changedY1, y1);
    }
}
