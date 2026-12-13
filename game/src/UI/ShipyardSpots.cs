using Earth2150.Simulation;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Units;
using Earth2150.World;
using Godot;

namespace Earth2150.UI;

/// <summary>
/// While a shipyard is being placed, every spot in view where one would stand is marked on the ground (World.PlacementMarks)
/// with the plan's verdict symbol (fine, no power network in reach, network short of power), as the original did
/// (option „Werftplätze anzeigen“, its interface.DrawWaterBasePlaces, on by default). The original marked the spots for
/// the heading the player had turned the shipyard to; the port turns a shipyard towards the water by itself
/// (UI.PlacementGhost), so a spot is marked when the shipyard fits there at any heading. Every cell in view near the
/// shore is checked, a few per frame, with the simulation's own rule (SimWorld.SiteProblem, by what the player knows of the map),
/// and checked again every two seconds, when the map changes and when the view moves; spots that leave the view are taken
/// off. Presentation only.
/// </summary>
public sealed class ShipyardSpots
{
    /// <summary>Site checks per frame (each up to four headings), and cells looked at per frame.</summary>
    private const int ChecksPerFrame = 24, CellsPerFrame = 4096;
    /// <summary>Ticks after which a finished pass starts again (buildings, units and power change).</summary>
    private const int RecheckTicks = 40;
    /// <summary>How far from a cell a shipyard reaches at any heading (its 4 × 4 area): water and land within it make a shore.</summary>
    private const int ShoreReach = 3;

    private readonly SimWorld _world;
    private readonly Func<PlacementMarks?> _marks;
    private readonly Func<SiteKnowledge?> _known;
    private readonly List<(int X, int Y)> _footprint = [];
    private int[] _checked = [];
    // Water cells above and left of each corner ((width + 1) × (height + 1)), for the shore test in constant time.
    private int[] _waterSums = [];
    private int _pass = 1, _gridVersion = -1, _passTick, _cursor;
    private Rect2I _area;
    private UnitStats? _stats;
    private bool _active;

    public ShipyardSpots(SimWorld world, Func<PlacementMarks?> marks, Func<SiteKnowledge?> known)
    {
        _world = world;
        _known = known;
        _marks = marks;
    }

    /// <summary>Spots marked now (QA).</summary>
    public int Marked => _marks()?.Counts.Spots ?? 0;

    /// <summary>
    /// Goes on checking the spots of a shipyard with <paramref name="stats"/> placed by <paramref name="player"/> in the
    /// cells of <paramref name="view"/> (clamped to the map).
    /// </summary>
    public void Update(UnitStats stats, int player, Rect2I view)
    {
        if (_marks() is not { } marks)
            return;
        var nav = _world.Nav;
        if (_checked.Length != nav.Width * nav.Height)
            _checked = new int[nav.Width * nav.Height];
        if (!_active || stats != _stats)
        {
            marks.ClearSpots();
            _stats = stats;
            _active = true;
            NewPass();
        }

        if (nav.Version != _gridVersion || _waterSums.Length != (nav.Width + 1) * (nav.Height + 1))
        {
            CountWater();
            NewPass();
        }

        var area = Clamp(view, nav.Width, nav.Height);
        if (area != _area)
        {
            // The view moved: spots out of it go, the cells in it are checked afresh.
            _area = area;
            marks.ClearSpotsOutside(area);
            NewPass();
        }

        var cells = _area.Size.X * _area.Size.Y;
        if (cells <= 0)
            return;

        var checks = 0;
        var known = _known();
        for (var looked = 0; looked < Math.Min(CellsPerFrame, cells) && checks < ChecksPerFrame; looked++)
        {
            _cursor = (_cursor + 1) % cells;
            int x = _area.Position.X + _cursor % _area.Size.X, y = _area.Position.Y + _cursor / _area.Size.X;
            var i = y * nav.Width + x;
            if (_checked[i] == _pass)
                continue;
            _checked[i] = _pass;
            if (!NearShore(x, y))
            {
                marks.SetSpot(x, y, 0);
                continue;
            }

            checks++;
            marks.SetSpot(x, y, Fits(stats, x, y, known)
                ? PlacementMarks.Mark(PlacementMarks.VerdictFrame(true, _world.PlacementPower(player, FixVec2.CellCenter(x, y), stats)))
                : (byte)0);
        }

        if (_world.Tick - _passTick >= RecheckTicks)
            NewPass();
    }

    /// <summary>Removes the spots (placement ended, another building, the option off).</summary>
    public void Stop()
    {
        if (!_active)
            return;
        _active = false;
        _stats = null;
        _marks()?.ClearSpots();
    }

    private void NewPass()
    {
        _pass++;
        _gridVersion = _world.Nav.Version;
        _passTick = _world.Tick;
    }

    private static Rect2I Clamp(Rect2I view, int width, int height)
    {
        var from = view.Position.Clamp(Vector2I.Zero, new Vector2I(width, height));
        var to = view.End.Clamp(Vector2I.Zero, new Vector2I(width, height));
        return new Rect2I(from, to - from);
    }

    /// <summary>Counts the map's water cells into <see cref="_waterSums"/> (again when the map changes).</summary>
    private void CountWater()
    {
        var nav = _world.Nav;
        int width = nav.Width, height = nav.Height, stride = width + 1;
        if (_waterSums.Length != stride * (height + 1))
            _waterSums = new int[stride * (height + 1)]; // row 0 and column 0 stay 0
        for (var y = 0; y < height; y++)
        {
            var row = 0;
            for (var x = 0; x < width; x++)
            {
                row += nav.IsWater(x, y) ? 1 : 0;
                _waterSums[(y + 1) * stride + x + 1] = _waterSums[y * stride + x + 1] + row;
            }
        }
    }

    /// <summary>Whether water and land both lie within a shipyard's reach of the cell (its 4 × 4 area at any heading), a quick test before the rule.</summary>
    private bool NearShore(int x, int y)
    {
        var nav = _world.Nav;
        var stride = nav.Width + 1;
        int x0 = Math.Max(x - ShoreReach, 0), y0 = Math.Max(y - ShoreReach, 0);
        int x1 = Math.Min(x + ShoreReach + 1, nav.Width), y1 = Math.Min(y + ShoreReach + 1, nav.Height);
        var water = _waterSums[y1 * stride + x1] - _waterSums[y0 * stride + x1] - _waterSums[y1 * stride + x0] + _waterSums[y0 * stride + x0];
        return water > 0 && water < (x1 - x0) * (y1 - y0);
    }

    /// <summary>Whether the shipyard stands at (<paramref name="x"/>, <paramref name="y"/>) at one of the four headings (the rule with the anchor, as the ghost asks it).</summary>
    private bool Fits(UnitStats stats, int x, int y, SiteKnowledge? known)
    {
        var shape = stats.Structure?.Footprint ?? FootprintShape.Single;
        for (var quarter = 0; quarter < 4; quarter++)
        {
            var heading = quarter * 16384;
            var offsets = shape.Offsets(FootprintShape.Bucket(heading));
            _footprint.Clear();
            for (var i = 0; i < offsets.Count; i++)
                _footprint.Add((x + offsets[i].X, y + offsets[i].Y));
            if (_world.SiteProblem(stats, _footprint, heading, (x, y), known) == null)
                return true;
        }

        return false;
    }
}
