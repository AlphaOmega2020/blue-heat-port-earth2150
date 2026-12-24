using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;
using Earth2150.Simulation.Vision;

namespace Earth2150.Simulation;

/// <summary>
/// What one player knows of the map for the placement previews and the mine preview with its click check: the ground of every
/// cell, the buildings, the walls and bridge pieces and the laser beams as the player last saw them. The site and line rules (<see cref="SimWorld.SiteProblem"/>,
/// <see cref="SimWorld.PlanWall"/> and the others) take one as their last argument and then judge by it instead of by the map as it
/// is, so a preview does not tell what was put up or torn down out of sight. A port decision: the original reads the live cells on
/// explored ground (docs/roadmap/interface.md, "Building placement").
/// <list type="bullet">
/// <item>A cell the player has never explored takes nothing ("unexplored") and tells nothing: whether inside a footprint or beside it
/// (a service cell, the open ground and pockets round a site, the water at a dock), the copy holds it occupied and without ground, and
/// every check reads it so. That keeps the mist from telling anything, not from differing with the order: a check that floods or
/// averages over the land beside a site (the pockets a building cuts off, the height a levelled area takes) can come out stricter
/// or looser than the order, which judges the map, where that land reaches into the mist.</item>
/// <item>A step between two cells the terrain closes or opens is as it was when both were last in sight, except that a cell explored
/// for the first time, seen or not, takes its steps to all its neighbours as the map has them then, one out of sight too (<see cref="SimWorld.CopyUnseenGround"/>);
/// what bridge decks make of the steps follows from the decks as the player knows them.</item>
/// <item>A cell in sight is as it is, except that an active beam over it counts only when both its posts are known (the screen draws
/// no other); one out of sight keeps the ground, the trench and the beams it had when last seen. A cell explored but never seen by
/// the copy (explored before it began, a loaded game: the copy is not saved; or a map revealed) takes from the map only what the
/// terrain gives, its cost following the live heights: no bridge deck, trench, tunnel or other work put there, which count once the cell is
/// seen (<see cref="SimWorld.CopyUnseenGround"/>).</item>
/// <item>A building is known once the player sees it (<see cref="SimWorld.IsVisibleTo"/>: sight, or the radar's marks), whole, and stays
/// as last seen until its place is seen without it or another building in its place is seen, as the screen keeps it
/// (World.SimulationView). Switching to watch another player starts the copy afresh from what that player has in sight and has
/// explored.</item>
/// <item>A trench is known once dug and seen; one only ordered, when the order is the player's own (the HUD draws no other).</item>
/// <item>An add-on counts for its master only when the player knows it; of the orders for add-ons below the transporters (LC), only
/// the player's own (<see cref="SimWorld.AddOnSiteProblem"/>).</item>
/// <item>Units count only while the player sees them.</item>
/// </list>
/// The ground's heights are read live: the terrain is drawn as it is, in sight or not. Whether a vertex is cliff rock is not (work on the
/// ground paints it, which the screen does not draw): it is as it was when a cell at it was last in sight, and for ground explored but
/// never seen by the copy as the map has it then (<see cref="TakeVertices"/>).
/// <para>Presentation only. The simulation never makes one and decides every order by the map itself, the same on every peer.
/// Follow it all the time (<see cref="Follow"/>), shown or not; nothing is allocated unless the map changes or a building is new.</para>
/// </summary>
public sealed class SiteKnowledge
{
    private const byte Beam = 1, Trench = 2;
    private const byte VertexSoil = 1, VertexRock = 2;

    private SimWorld? _world;
    private TerrainHeights? _terrain;
    // Per vertex: 0 not taken over yet, else whether it was cliff rock when last seen (VertexSoil, VertexRock). Paint is not drawn, so
    // it is not read live (TakeVertices).
    private byte[] _vertices = [];
    private readonly NavGrid?[] _nav = new NavGrid?[2];
    // Per layer, one byte a cell: a beam as last seen, a dug trench as last seen.
    private readonly byte[][] _cells = [[], []];
    // The cells under the beams the player knows of, marked afresh for every copy of the cells in sight.
    private bool[] _beams = [];
    // Surface cells with a known wall segment or bridge piece (how many).
    private int[] _works = [];
    // Surface cells the player never explored: held occupied and without ground until they are explored (Start, FollowCells).
    private bool[] _closed = [];
    // The corners the level's own buildings keep open on those cells, set when the cell is opened.
    private byte[] _closedCorners = [];
    private readonly List<SiteBuilding> _buildings = [];
    private readonly Dictionary<int, int> _index = new();
    private (int Tick, int Vision, int VisionBelow, int Nav, int NavBelow, int Links) _followed;
    private bool _buildingsChanged;

    /// <summary>The player whose knowledge it is, -1 while it follows nobody (then it must not be asked).</summary>
    public int Player { get; private set; } = -1;

    /// <summary>The buildings, walls and bridge pieces the player knows of now (QA).</summary>
    public int BuildingCount => _buildings.Count;

    internal IReadOnlyList<SiteBuilding> Buildings => _buildings;

    /// <summary>The layer's grid as the player knows it.</summary>
    internal NavGrid Nav(int layer) => _nav[layer & 1] ?? throw new InvalidOperationException("The site knowledge follows no player.");

    /// <summary>
    /// Brings the copy up to date with what <paramref name="player"/> sees now; another world, player or map size starts it over, so
    /// after a switch to another player it holds only what that player sees and has explored, although the screen still draws the
    /// buildings it remembered (World.SimulationView.RememberFor). Only the player's own sight counts, also while the fog of war is
    /// off: looking at the map without it teaches nothing, as for the buildings the screen remembers (World.SimulationView.Remember).
    /// </summary>
    public void Follow(SimWorld world, int player)
    {
        if (!VisionGrid.IsPlayer(player))
        {
            Forget();
            return;
        }

        if (!ReferenceEquals(world, _world) || player != Player || _nav[0] is not { } surface || surface.Width != world.Nav.Width || surface.Height != world.Nav.Height ||
            !ReferenceEquals(world.Heights, _terrain))
            Start(world, player);
        var now = (world.Tick, world.Vision.Version, world.UndergroundVision.Version, world.Nav.Version, world.Underground.Version, world.LaserLinksVersion);
        if (now == _followed)
            return;
        var before = _followed;
        _followed = now;
        FollowBuildings(world);
        // The cells in sight change with the sight, the grids and the beams; what is known of the towers decides which beams are.
        if (before.Vision != now.Item2 || before.VisionBelow != now.Item3 || before.Nav != now.Item4 || before.NavBelow != now.Item5 ||
            before.Links != now.Item6 || _buildingsChanged)
        {
            FollowCells(world, SimWorld.SurfaceLayer);
            if (world.HasUnderground)
                FollowCells(world, SimWorld.UndergroundLayer);
        }

        _buildingsChanged = false;
    }

    /// <summary>
    /// Drops everything (it follows nobody): while a load's fast-forward steps the world behind the loading screen. The next
    /// <see cref="Follow"/> starts from what the player sees then.
    /// </summary>
    public void Forget()
    {
        _world = null;
        _terrain = null;
        Player = -1;
        _nav[0] = _nav[1] = null;
        _buildings.Clear();
        _index.Clear();
    }

    /// <summary>Whether the player has explored the cell of the layer, the surface's by default (false outside the map).</summary>
    public bool IsExplored(int x, int y, int layer = SimWorld.SurfaceLayer) => _world != null && _world.IsExplored(Player, x, y, layer);

    /// <summary>Whether the vertex was cliff rock when the player last had a cell at it in sight (clamped to the grid; false for one never taken over).</summary>
    internal bool IsRock(int x, int y) =>
        _terrain is { } terrain && _vertices[System.Math.Clamp(y, 0, terrain.VerticesY - 1) * terrain.VerticesX + System.Math.Clamp(x, 0, terrain.VerticesX - 1)] == VertexRock;

    /// <summary>Whether a wall segment or bridge piece, finished or not, stands on the surface cell as far as the player knows.</summary>
    internal bool HasWorks(int x, int y) => Nav(SimWorld.SurfaceLayer).InBounds(x, y) && _works[y * Nav(SimWorld.SurfaceLayer).Width + x] > 0;

    /// <summary>Whether a wall segment of the type, finished or not, stands on the surface cell as far as the player knows.</summary>
    internal bool HasWall(int x, int y, string blueprint)
    {
        if (!HasWorks(x, y))
            return false;
        foreach (var building in _buildings)
        {
            if (building.Works && building.Anchor == (x, y) && building.Stats.Works == WorksKind.Wall && building.Unit.TypeId == blueprint)
                return true;
        }

        return false;
    }

    /// <summary>Whether the surface cell has a trench as far as the player knows: one last seen there, or ordered by the player.</summary>
    internal bool HasTrench(int x, int y)
    {
        var nav = Nav(SimWorld.SurfaceLayer);
        if (!nav.InBounds(x, y) || _world == null)
            return false;
        if ((_cells[0][y * nav.Width + x] & Trench) != 0)
            return true;
        var orders = _world.TrenchOrders;
        for (var i = 0; i < orders.Count; i++) // no foreach: it would box the list's enumerator
        {
            if (orders[i].Player == Player && Undug(orders[i], x, y))
                return true;
        }

        return false;
    }

    /// <summary>Whether the trench order still has to dig the cell.</summary>
    private static bool Undug(TerraformJob order, int x, int y)
    {
        for (var i = order.Index; i < order.Cells.Count; i++)
        {
            if (order.Cells[i] == (x, y))
                return true;
        }

        return false;
    }

    /// <summary>Whether a trench is dug on the cell, an order for it not counted.</summary>
    private static bool IsDug(SimWorld world, int x, int y)
    {
        if (!world.IsTrenchCell(x, y))
            return false;
        var orders = world.TrenchOrders;
        for (var i = 0; i < orders.Count; i++)
        {
            if (Undug(orders[i], x, y))
                return false;
        }

        return true;
    }

    /// <summary>Whether the player sees the unit now.</summary>
    internal bool Sees(Unit unit) => _world != null && _world.IsVisibleTo(Player, unit);

    private void Start(SimWorld world, int player)
    {
        Forget();
        (_world, Player) = (world, player);
        _terrain = world.Heights;
        _vertices = _terrain == null ? [] : new byte[_terrain.VerticesX * _terrain.VerticesY];
        _followed = (-1, -1, -1, -1, -1, -1);
        _works = new int[world.Nav.Width * world.Nav.Height];
        _closed = new bool[_works.Length];
        _closedCorners = new byte[_works.Length];
        for (var layer = 0; layer < 2; layer++)
        {
            var live = world.NavFor(layer);
            var nav = _nav[layer] = new NavGrid(live.Width, live.Height);
            if (live.HasSteps)
                nav.EnableSteps();
            var cells = _cells[layer] = new byte[live.Width * live.Height];
            // What occupies a cell for good (the level's neutral buildings and objects, drawn from the start) is what no unit's
            // footprint and no beam accounts for.
            var others = new int[cells.Length];
            var ofUnit = new bool[cells.Length]; // a unit's footprint covers the cell: the corners there may be its, which tell nothing before it is seen
            foreach (var unit in world.Units)
            {
                if (unit.Layer != layer)
                    continue;
                foreach (var (x, y) in unit.Footprint)
                {
                    if (!live.InBounds(x, y))
                        continue;
                    others[y * live.Width + x]++;
                    ofUnit[y * live.Width + x] = true;
                }
            }

            if (layer == SimWorld.SurfaceLayer)
            {
                foreach (var link in world.LaserLinks)
                {
                    if (!link.Active)
                        continue;
                    foreach (var (x, y) in link.Cells)
                    {
                        if (live.InBounds(x, y))
                            others[y * live.Width + x]++;
                    }
                }
            }

            for (var i = 0; i < cells.Length; i++)
            {
                int x = i % live.Width, y = i / live.Width;
                // The corners of the level's own buildings, as on the map: no unit stands there, so they were there from the start.
                byte corners = 0;
                if (live.OccupancyCount(x, y) > others[i])
                {
                    nav.Occupy(x, y, true);
                    corners = ofUnit[i] ? (byte)0 : live.OpenCorners(x, y);
                }

                if (layer == SimWorld.SurfaceLayer && !world.IsExplored(player, x, y))
                {
                    _closed[i] = true; // no ground: nothing of what lies there is read, whatever asks (FollowCells opens it)
                    _closedCorners[i] = corners;
                    nav.Occupy(x, y, true);
                    continue;
                }

                if (corners != 0)
                    nav.SetOpenCorners(x, y, corners);
                // Out of sight as far as is known: FollowCells copies the cells in sight as they are, straight after.
                world.CopyUnseenGround(nav, layer, x, y);
                if (layer == SimWorld.SurfaceLayer)
                    TakeVertices(x, y, false);
            }
        }
    }

    private void FollowBuildings(SimWorld world)
    {
        var units = world.Units;
        for (var i = 0; i < units.Count; i++) // no foreach: it would box the list's enumerator every tick
        {
            var unit = units[i];
            if (unit.IsAlive && (unit.IsStructure || unit.Stats.Works != WorksKind.None) && Sees(unit))
                Set(unit.Id, world.SiteBuildingOf(unit));
        }

        for (var i = _buildings.Count - 1; i >= 0; i--)
        {
            // A building that is gone goes as its model does (SimulationView.KeepAsGhost): the player's own and its allies' and one
            // under the radar at once, others when a cell of theirs is in sight.
            var unit = _buildings[i].Unit;
            if (world.Find(unit.Id) == null && (Sees(unit) || ReplacedInSight(world, unit)))
                RemoveAt(i);
        }
    }

    /// <summary>
    /// Whether a building that is gone has another one in its place that the player sees: the screen forgets the old one as soon as it
    /// sees the new, a rebuilt or handed-over building, by whatever it sees it (SimulationView.ForgetReplaced). The new one, seen, is
    /// known already (<see cref="FollowBuildings"/> sets it first).
    /// </summary>
    private bool ReplacedInSight(SimWorld world, Unit gone)
    {
        for (var i = 0; i < _buildings.Count; i++)
        {
            var unit = _buildings[i].Unit;
            if (unit.IsStructure && unit.Layer == gone.Layer && unit.Position == gone.Position && world.Find(unit.Id) != null && Sees(unit))
                return true;
        }

        return false;
    }

    private void Set(int id, in SiteBuilding building)
    {
        if (_index.TryGetValue(id, out var at))
        {
            if (_buildings[at] == building)
                return;
            Mark(_buildings[at], false);
            _buildings[at] = building;
        }
        else
        {
            _index[id] = _buildings.Count;
            _buildings.Add(building);
        }

        Mark(building, true);
        _buildingsChanged = true;
    }

    private void RemoveAt(int at)
    {
        Mark(_buildings[at], false);
        _index.Remove(_buildings[at].Unit.Id);
        var last = _buildings.Count - 1;
        if (at != last)
        {
            _buildings[at] = _buildings[last];
            _index[_buildings[at].Unit.Id] = at;
        }

        _buildings.RemoveAt(last);
        _buildingsChanged = true;
    }

    /// <summary>
    /// Puts a building's cells on the known grid, or takes them off, with the corners its mesh keeps open: as the map does it
    /// (<see cref="SimWorld.StampOpenCorners"/>, <see cref="SimWorld.ReleaseFootprint"/>), so a diagonal past it steps as on the map.
    /// </summary>
    private void Mark(in SiteBuilding building, bool stands)
    {
        var nav = Nav(building.Layer);
        if (stands)
        {
            for (var i = 0; i < building.Footprint.Count; i++)
                nav.Occupy(building.Footprint[i].X, building.Footprint[i].Y, true);
            SimWorld.StampOpenCorners(nav, building.Stats, building.Heading, building.Anchor, building.Footprint);
        }
        else
        {
            var shared = SimWorld.ClearOpenCorners(nav, building.Stats, building.Heading, building.Anchor, building.Footprint);
            for (var i = 0; i < building.Footprint.Count; i++)
                nav.Occupy(building.Footprint[i].X, building.Footprint[i].Y, false);
            if (shared)
                StampOthers(nav, building);
        }

        if (building.Works && nav.InBounds(building.Anchor.X, building.Anchor.Y))
            _works[building.Anchor.Y * nav.Width + building.Anchor.X] += stands ? 1 : -1;
    }

    /// <summary>
    /// The known buildings that share a cell with <paramref name="gone"/> mark their corners there again, in the order of the map's
    /// units (by id), as <see cref="SimWorld.ReleaseFootprint"/> does. Nothing is allocated: the next id up is searched for.
    /// </summary>
    private void StampOthers(NavGrid nav, in SiteBuilding gone)
    {
        var after = int.MinValue;
        while (true)
        {
            var next = -1;
            for (var i = 0; i < _buildings.Count; i++)
            {
                var other = _buildings[i];
                if (other.Unit.Id <= after || other.Unit.Id == gone.Unit.Id || other.Layer != gone.Layer || (next >= 0 && other.Unit.Id >= _buildings[next].Unit.Id))
                    continue;
                for (var c = 0; c < other.Footprint.Count; c++)
                {
                    if (SimWorld.Covers(gone.Footprint, other.Footprint[c]))
                    {
                        next = i;
                        break;
                    }
                }
            }

            if (next < 0)
                return;
            var building = _buildings[next];
            SimWorld.StampOpenCorners(nav, building.Stats, building.Heading, building.Anchor, building.Footprint, gone.Footprint);
            after = building.Unit.Id;
        }
    }

    /// <summary>Copies the ground, the trenches and the beams of the layer's cells in sight, and opens the surface cells explored since.</summary>
    private void FollowCells(SimWorld world, int layer)
    {
        var live = world.NavFor(layer);
        var nav = Nav(layer);
        var cells = _cells[layer];
        var surface = layer == SimWorld.SurfaceLayer;
        if (surface)
            MarkKnownBeams(world, live);

        var visible = world.VisionFor(layer).VisibleMasks;
        var explored = world.VisionFor(layer).ExploredMasks;
        var bit = 1 << Player;
        for (var i = 0; i < cells.Length; i++)
        {
            if (surface && _closed[i] && (explored[i] & bit) != 0)
            {
                // Explored now, in sight or not (a map revealed): the ground as for any cell out of sight (Start); what is built or dug
                // there counts once the cell is seen (just below). A beam over it stays marked: its occupancy is counted already.
                int ex = i % live.Width, ey = i / live.Width;
                _closed[i] = false;
                nav.Occupy(ex, ey, false);
                if (_closedCorners[i] != 0)
                    nav.SetOpenCorners(ex, ey, _closedCorners[i]);
                world.CopyUnseenGround(nav, layer, ex, ey);
                TakeVertices(ex, ey, false);
                cells[i] = (byte)(cells[i] & Beam);
            }

            if ((visible[i] & bit) == 0)
                continue;
            int x = i % live.Width, y = i / live.Width;
            nav.CopyGround(live, x, y);
            nav.CopySteps(live, x, y, SeenSteps(visible, bit, i, x, y, live.Width));
            if (!surface)
                continue;
            TakeVertices(x, y, true);
            var beam = _beams[i];
            if (beam != ((cells[i] & Beam) != 0))
                nav.Occupy(x, y, beam);
            cells[i] = (byte)((beam ? Beam : 0) | (IsDug(world, x, y) ? Trench : 0));
        }
    }

    /// <summary>
    /// Takes the material of a surface cell's four vertices from the map: all of them while a cell at them is in sight
    /// (<paramref name="seen"/>), else (a cell explored for the first time, <see cref="SimWorld.CopyUnseenGround"/>) only those not taken
    /// over yet, so that a neighbour's memory is not overwritten by the map as it is now. Nothing is allocated.
    /// </summary>
    private void TakeVertices(int x, int y, bool seen)
    {
        if (_terrain is not { } terrain)
            return;
        for (var k = 0; k < 4; k++)
        {
            int vx = x + (k & 1), vy = y + (k >> 1);
            if (vx >= terrain.VerticesX || vy >= terrain.VerticesY)
                continue;
            var i = vy * terrain.VerticesX + vx;
            if (seen || _vertices[i] == 0)
                _vertices[i] = terrain.MaterialAt(vx, vy) == TerrainHeights.MaterialRock ? VertexRock : VertexSoil;
        }
    }

    /// <summary>The steps held by a cell in sight whose other cell is in sight too: only these are copied, the others stay as last seen.</summary>
    private static int SeenSteps(ReadOnlySpan<ushort> visible, int bit, int i, int x, int y, int width)
    {
        var steps = x > 0 && (visible[i - 1] & bit) != 0 ? NavGrid.StepWest : 0;
        if (y == 0)
            return steps;
        if ((visible[i - width] & bit) != 0)
            steps |= NavGrid.StepNorth;
        if (x > 0 && (visible[i - width - 1] & bit) != 0)
            steps |= NavGrid.StepNorthWest;
        if (x + 1 < width && (visible[i - width + 1] & bit) != 0)
            steps |= NavGrid.StepNorthEast;
        return steps;
    }

    /// <summary>The cells of the active beams whose two towers the player knows of (the screen draws no other, see EdgeGridMasks.MarkHiddenBeams).</summary>
    private void MarkKnownBeams(SimWorld world, NavGrid nav)
    {
        if (_beams.Length != nav.Width * nav.Height)
            _beams = new bool[nav.Width * nav.Height];
        else
            Array.Clear(_beams);
        var links = world.LaserLinks;
        for (var i = 0; i < links.Count; i++)
        {
            var link = links[i];
            if (!link.Active || !_index.ContainsKey(link.TowerA) || !_index.ContainsKey(link.TowerB))
                continue;
            for (var c = 0; c < link.Cells.Count; c++)
            {
                var (x, y) = link.Cells[c];
                if (nav.InBounds(x, y))
                    _beams[y * nav.Width + x] = true;
            }
        }
    }
}

/// <summary>
/// A building, wall segment or bridge piece as the site rules read it: from the world itself, or as a player last saw it
/// (<see cref="SiteKnowledge"/>). <paramref name="Level"/> is the height it stands at; <paramref name="Works"/>: it takes its
/// anchor cell as a wall segment or bridge piece; <paramref name="AddOnOf"/>: the master it is attached to (0 = none).
/// </summary>
internal readonly record struct SiteBuilding(Unit Unit, UnitStats Stats, int Owner, int Layer, (int X, int Y) Anchor, int Heading,
    IReadOnlyList<(int X, int Y)> Footprint, int Level, bool Works, int AddOnOf);
