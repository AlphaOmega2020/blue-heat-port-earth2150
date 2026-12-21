using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;

namespace Earth2150.Simulation;

/// <summary>A unit rode a tunnel entrance's lift to another layer (presentation moves it between the layer views).</summary>
public sealed record UnitLayerChanged(int Tick, int UnitId, int Layer, int X, int Y) : SimEvent(Tick);

/// <summary>
/// The underground layer. Levels have a second navigation grid under the map (<see cref="Underground"/>, passable on
/// tunnel cells only). Every unit is on one <see cref="Unit.Layer"/>; units on different layers never collide, see or
/// fight each other. Tunnel entrances (<see cref="StructureRole.TunnelEntrance"/>) connect the layers: where a finished
/// entrance stands on both layers at the same cell, ground and hover units ride its lift for <see cref="LiftDuration"/>
/// ticks, changing layer halfway. Paths cross layers through entrances (<see cref="LayeredPathfinder"/>); a layer change
/// shows up in <see cref="Unit.CurrentPath"/> as the same cell twice in a row. Vision is kept per layer
/// (<see cref="UndergroundVision"/>).
/// </summary>
public sealed partial class SimWorld
{
    public const int SurfaceLayer = 0;
    public const int UndergroundLayer = 1;

    /// <summary>Duration of a lift ride (2 seconds); the unit changes layer halfway.</summary>
    public const int LiftDuration = 2 * TicksPerSecond;

    private NavGrid? _underground;
    private NavGrid? _solidRock;
    private Pathfinder? _undergroundPathfinder;
    private LayeredPathfinder? _layeredPathfinder;
    private readonly HashSet<int> _entrances = [];
    private int _entrancesTick = -1;

    /// <summary>Whether the level has an underground layer (see <see cref="SetUnderground"/>).</summary>
    public bool HasUnderground => _underground != null;

    /// <summary>
    /// Navigation grid of the underground layer: tunnel cells are passable, rock is blocked. Without an underground
    /// (<see cref="HasUnderground"/> false) it is entirely rock.
    /// </summary>
    public NavGrid Underground => _underground ?? (_solidRock ??= new NavGrid(Nav.Width, Nav.Height, NavGrid.Blocked));

    /// <summary>
    /// Installs the underground grid (same size as <see cref="Nav"/>) and optionally the LND tunnel plane per cell (profile
    /// ids, rock 0x40, hard rock 0x41; copied, it changes when builders dig); call before the first step.
    /// </summary>
    public void SetUnderground(NavGrid underground, byte[]? tunnelPlane = null)
    {
        if (underground.Width != Nav.Width || underground.Height != Nav.Height)
            throw new ArgumentException("The underground grid must have the size of the surface grid.", nameof(underground));
        if (tunnelPlane != null && tunnelPlane.Length != Nav.Width * Nav.Height)
            throw new ArgumentException("The tunnel plane must have one value per cell.", nameof(tunnelPlane));
        _underground = underground;
        _tunnelPlane = tunnelPlane?.ToArray();
        _undergroundPathfinder = null;
        _layeredPathfinder = null;
    }

    /// <summary>Navigation grid of a layer (0 surface, 1 underground).</summary>
    public NavGrid NavFor(int layer) => layer == UndergroundLayer ? Underground : Nav;

    /// <summary>Whether the layers connect at the cell: a finished, living entrance stands there on both layers.</summary>
    public bool IsEntranceCell(int x, int y) => Nav.InBounds(x, y) && EntranceCells().Contains(y * Nav.Width + x);

    /// <summary>Cells (y * width + x) where the layers connect, rebuilt once per tick.</summary>
    private HashSet<int> EntranceCells()
    {
        if (_entrancesTick == Tick)
            return _entrances;
        _entrancesTick = Tick;
        _entrances.Clear();
        if (_underground == null)
            return _entrances;

        HashSet<int>? surface = null, underground = null;
        foreach (var unit in _units)
        {
            if (!unit.IsAlive || unit.UnderConstruction || unit.Stats.Structure?.Role != StructureRole.TunnelEntrance)
                continue;
            var (x, y) = unit.Position.Cell;
            if (!Nav.InBounds(x, y))
                continue;
            if (unit.Layer == UndergroundLayer)
                (underground ??= []).Add(y * Nav.Width + x);
            else
                (surface ??= []).Add(y * Nav.Width + x);
        }

        if (surface != null && underground != null)
        {
            foreach (var cell in surface)
            {
                if (underground.Contains(cell))
                    _entrances.Add(cell);
            }
        }

        return _entrances;
    }

    /// <summary>The search over both layers (it shares the layers' cost and region caches).</summary>
    private LayeredPathfinder Layered() =>
        _layeredPathfinder ??= new LayeredPathfinder(Nav, Underground, _pathfinder, PathfinderFor(UndergroundLayer));

    /// <summary>
    /// Plans a path that may change layer, from <paramref name="from"/> (default: the unit's cell) on its layer. Without
    /// entrances a search stays on one layer (as on maps without an underground); a unit halfway through a lift ride
    /// plans from where the ride ends.
    /// </summary>
    private void PlanLayeredPath(Unit unit, (int X, int Y) goal, int goalLayer, (int X, int Y)? from = null)
    {
        var start = from ?? unit.Position.Cell;
        var fromLayer = unit.Layer;
        var riding = unit.LiftTicks > 0 && unit.Layer != unit.LiftTarget;
        if (riding)
        {
            // The ride consumes one repeated waypoint (see UpdateLift); the new path continues from the other layer.
            fromLayer = unit.LiftTarget;
            unit.Path.Add(start);
        }

        var entrances = EntranceCells();
        if (fromLayer == goalLayer && (entrances.Count == 0 || !LayeredPathfinder.CanTransfer(unit.Stats.Movement)))
        {
            var single = fromLayer == UndergroundLayer ? _undergroundPathfinder ??= new Pathfinder(Underground) : _pathfinder;
            unit.Path.AddRange(single.FindPath(start, goal, unit.Stats.Movement));
            return;
        }

        var layer = fromLayer;
        foreach (var (x, y, stepLayer) in Layered().FindPath(start, fromLayer, goal, goalLayer, unit.Stats.Movement, entrances))
        {
            // A layer change happens in place: the cell is repeated (the first time the start cell itself).
            if (stepLayer != layer && (unit.Path.Count == 0 || unit.Path[^1] != (x, y)))
                unit.Path.Add((x, y));
            unit.Path.Add((x, y));
            layer = stepLayer;
        }
    }

    /// <summary>Layer a unit's current path ends on (each repeated cell is a layer change).</summary>
    private static int PathEndLayer(Unit unit)
    {
        // A ride in progress counts as done (its repeated waypoint is the current one).
        var layer = unit.LiftTicks > 0 && unit.Layer != unit.LiftTarget ? unit.LiftTarget : unit.Layer;
        var path = unit.Path;
        for (var i = unit.PathIndex + 1; i < path.Count; i++)
        {
            if (path[i] == path[i - 1])
                layer = 1 - layer;
        }

        return layer;
    }

    /// <summary>
    /// Called when a unit reached a waypoint and the next one is the same cell: it drives onto the entrance's lift.
    /// A stale path (the entrance is gone) is dropped. False when the cell at the other end is taken: the unit waits.
    /// </summary>
    private bool BeginLift(Unit unit)
    {
        var (x, y) = unit.Path[unit.PathIndex];
        if (!IsEntranceCell(x, y))
        {
            StopAtLostEntrance(unit);
            return true;
        }

        // One unit on a lift at a time: the cell at the other end must be free (a unit standing there is asked to step aside). The
        // unit holds it from now on, so nobody there drives onto it while the lift goes (SimWorld.Cells: on both layers' cell).
        if (!CellIsFree(1 - unit.Layer, x, y, unit))
            return false;
        ClaimCell(unit, 1 - unit.Layer, x, y);
        unit.Position = FixVec2.CellCenter(x, y);
        unit.LiftTicks = LiftDuration;
        unit.LiftTarget = 1 - unit.Layer;
        return true;
    }

    /// <summary>Advances a lift ride; returns true while the unit is on a lift (it does not move meanwhile).</summary>
    private bool UpdateLift(Unit unit)
    {
        if (unit.LiftTicks <= 0)
            return false;
        unit.LiftTicks--;
        if (unit.Layer != unit.LiftTarget && unit.LiftTicks <= LiftDuration / 2)
        {
            var (x, y) = unit.Position.Cell;
            if (!IsEntranceCell(x, y) || !NavFor(unit.LiftTarget).IsPassable(x, y, unit.Stats.Movement))
            {
                StopAtLostEntrance(unit);
                return true;
            }

            unit.Layer = unit.LiftTarget;
            if (unit.PathIndex < unit.Path.Count && unit.Path[unit.PathIndex] == (x, y))
                unit.PathIndex++;
            _events.Add(new UnitLayerChanged(Tick, unit.Id, unit.Layer, x, y));
        }

        if (unit.LiftTicks == 0 && unit.PathIndex >= unit.Path.Count)
        {
            unit.Path.Clear();
            unit.AttackMoving = false;
            // A move that ended on the lift drives on to the point of the entrance it came out of, whoever owns that (SimWorld.Teleport,
            // DriveOnFrom).
            if (unit.Order == UnitOrder.Move && !DriveOnFrom(unit, EntranceAt(unit.Position.Cell, unit.Layer)))
                unit.Order = UnitOrder.Idle;
        }

        return true;
    }

    /// <summary>The finished tunnel entrance standing at the cell on the layer, or null.</summary>
    private Unit? EntranceAt((int X, int Y) cell, int layer)
    {
        foreach (var other in _units)
        {
            if (other.IsAlive && !other.UnderConstruction && other.Layer == layer && other.Position.Cell == cell &&
                other.Stats.Structure?.Role == StructureRole.TunnelEntrance)
                return other;
        }

        return null;
    }

    private static void StopAtLostEntrance(Unit unit)
    {
        unit.LiftTicks = 0;
        unit.Path.Clear();
        unit.AttackMoving = false;
        if (unit.Order == UnitOrder.Move)
            unit.Order = UnitOrder.Idle;
    }
}
