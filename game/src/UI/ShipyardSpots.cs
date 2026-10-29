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
/// (UI.PlacementGhost), so a spot is marked when the shipyard fits there at any heading. The cells in view are checked a
/// few per frame with the simulation's own rule (SimWorld.SiteProblem) and checked again every two seconds and when the
/// map changes. Presentation only.
/// </summary>
public sealed class ShipyardSpots
{
    /// <summary>Site checks per frame (each up to four headings), and cells looked at per frame.</summary>
    private const int ChecksPerFrame = 24, CellsPerFrame = 4096;
    /// <summary>Ticks after which a finished pass starts again (buildings, units and power change).</summary>
    private const int RecheckTicks = 40;
    /// <summary>The most cells on a side of the area looked at (zoomed far out).</summary>
    private const int MaxSide = 128;

    private readonly SimWorld _world;
    private readonly Func<PlacementMarks?> _marks;
    private readonly List<(int X, int Y)> _footprint = [];
    private int[] _checked = [];
    private int _pass = 1, _gridVersion = -1, _passTick, _cursor;
    private Rect2I _area;
    private UnitStats? _stats;
    private bool _active;

    public ShipyardSpots(SimWorld world, Func<PlacementMarks?> marks)
    {
        _world = world;
        _marks = marks;
    }

    /// <summary>Spots marked now (QA).</summary>
    public int Marked => _marks()?.Counts.Spots ?? 0;

    /// <summary>
    /// Goes on checking the spots of a shipyard with <paramref name="stats"/> placed by <paramref name="player"/> in the
    /// cells of <paramref name="view"/> (clamped to the map and to <see cref="MaxSide"/>).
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

        if (nav.Version != _gridVersion)
            NewPass();
        _area = Clamp(view, nav.Width, nav.Height);
        var cells = _area.Size.X * _area.Size.Y;
        if (cells <= 0)
            return;

        var checks = 0;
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
            marks.SetSpot(x, y, Fits(stats, x, y)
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
        var centre = view.Position + view.Size / 2;
        var size = new Vector2I(Math.Min(view.Size.X, MaxSide), Math.Min(view.Size.Y, MaxSide));
        var from = (centre - size / 2).Clamp(Vector2I.Zero, new Vector2I(width, height));
        var to = (centre - size / 2 + size).Clamp(Vector2I.Zero, new Vector2I(width, height));
        return new Rect2I(from, to - from);
    }

    /// <summary>Whether water and land both lie within a shipyard's reach of the cell (its 4 × 4 area at any heading), a quick test before the rule.</summary>
    private bool NearShore(int x, int y)
    {
        var nav = _world.Nav;
        bool water = false, land = false;
        for (var dy = -3; dy <= 3; dy++)
        {
            for (var dx = -3; dx <= 3; dx++)
            {
                if (!nav.InBounds(x + dx, y + dy))
                    continue;
                if (nav.IsWater(x + dx, y + dy))
                    water = true;
                else
                    land = true;
                if (water && land)
                    return true;
            }
        }

        return false;
    }

    /// <summary>Whether the shipyard stands at (<paramref name="x"/>, <paramref name="y"/>) at one of the four headings (the rule with the anchor, as the ghost asks it).</summary>
    private bool Fits(UnitStats stats, int x, int y)
    {
        var shape = stats.Structure?.Footprint ?? FootprintShape.Single;
        for (var quarter = 0; quarter < 4; quarter++)
        {
            var heading = quarter * 16384;
            var offsets = shape.Offsets(FootprintShape.Bucket(heading));
            _footprint.Clear();
            for (var i = 0; i < offsets.Count; i++)
                _footprint.Add((x + offsets[i].X, y + offsets[i].Y));
            if (_world.SiteProblem(stats, _footprint, heading, (x, y)) == null)
                return true;
        }

        return false;
    }
}
