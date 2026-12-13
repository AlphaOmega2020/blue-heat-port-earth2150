using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;
using Earth2150.Simulation.Vision;

namespace Earth2150.Simulation;

/// <summary>
/// What one player knows of the map for the placement previews: the ground of every cell, the buildings, the walls and bridge
/// pieces and the laser beams as the player last saw them. The site and line rules (<see cref="SimWorld.SiteProblem"/>,
/// <see cref="SimWorld.PlanWall"/> and the others) take one as their last argument and then judge by it instead of by the map as it
/// is, so a preview does not tell what was put up or torn down out of sight. A port decision: the original reads the live cells on
/// explored ground (docs/roadmap/interface.md, "Building placement").
/// <list type="bullet">
/// <item>A cell the player has never explored takes nothing ("unexplored").</item>
/// <item>A cell in sight is as it is; one out of sight keeps the ground and the beams it had when last seen, and one explored
/// before the copy began (a loaded game: the copy is not saved) the ground it had then.</item>
/// <item>A building is known once the player sees it (<see cref="SimWorld.IsVisibleTo"/>: sight, or the radar's marks), whole, and stays
/// as last seen until its place is seen without it, as the screen keeps it (World.SimulationView).</item>
/// <item>A trench is known once dug; one only ordered, when the order is the player's own (the HUD draws no other).</item>
/// <item>Units count only while the player sees them.</item>
/// </list>
/// The ground's heights are read live: the terrain is drawn as it is, in sight or not.
/// <para>Presentation only. The simulation never makes one and decides every order by the map itself, the same on every peer.
/// Follow it all the time (<see cref="Follow"/>), shown or not; nothing is allocated unless the map changes or a building is new.</para>
/// </summary>
public sealed class SiteKnowledge
{
    private const byte Beam = 1, Trench = 2;

    private SimWorld? _world;
    private readonly NavGrid?[] _nav = new NavGrid?[2];
    // Per layer, one byte a cell: a beam as last seen, a dug trench as last seen.
    private readonly byte[][] _cells = [[], []];
    // The cells under the beams the player knows of, marked afresh for every copy of the cells in sight.
    private bool[] _beams = [];
    // Surface cells with a known wall segment or bridge piece (how many).
    private int[] _works = [];
    private readonly List<SiteBuilding> _buildings = [];
    private readonly Dictionary<int, int> _index = new();
    private readonly List<TerraformJob> _trenchOrders = [];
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
    /// Brings the copy up to date with what <paramref name="player"/> sees now; another world, player or map size starts it over. Only
    /// the player's own sight counts, also while the fog of war is off: looking at the map without it teaches nothing, as for the
    /// buildings the screen remembers (World.SimulationView.Remember).
    /// </summary>
    public void Follow(SimWorld world, int player)
    {
        if (!VisionGrid.IsPlayer(player))
        {
            Forget();
            return;
        }

        if (!ReferenceEquals(world, _world) || player != Player || _nav[0] is not { } surface || surface.Width != world.Nav.Width || surface.Height != world.Nav.Height)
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
        Player = -1;
        _nav[0] = _nav[1] = null;
        _buildings.Clear();
        _index.Clear();
        _trenchOrders.Clear();
    }

    /// <summary>Whether the player has explored the cell of the layer, the surface's by default (false outside the map).</summary>
    public bool IsExplored(int x, int y, int layer = SimWorld.SurfaceLayer) => _world != null && _world.IsExplored(Player, x, y, layer);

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
        _world.TrenchOrders(_trenchOrders);
        foreach (var order in _trenchOrders)
        {
            if (order.Player == Player && Undug(order, x, y))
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

    /// <summary>Whether a trench is dug on the cell, an order for it not counted (<see cref="_trenchOrders"/> is up to date).</summary>
    private bool IsDug(SimWorld world, int x, int y)
    {
        if (!world.IsTrenchCell(x, y))
            return false;
        foreach (var order in _trenchOrders)
        {
            if (Undug(order, x, y))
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
        _followed = (-1, -1, -1, -1, -1, -1);
        _works = new int[world.Nav.Width * world.Nav.Height];
        world.TrenchOrders(_trenchOrders);
        for (var layer = 0; layer < 2; layer++)
        {
            var live = world.NavFor(layer);
            var nav = _nav[layer] = new NavGrid(live.Width, live.Height);
            var cells = _cells[layer] = new byte[live.Width * live.Height];
            // What occupies a cell for good (the level's neutral buildings and objects, drawn from the start) is what no unit's
            // footprint and no beam accounts for.
            var others = new int[cells.Length];
            foreach (var unit in world.Units)
            {
                if (unit.Layer != layer)
                    continue;
                foreach (var (x, y) in unit.Footprint)
                {
                    if (live.InBounds(x, y))
                        others[y * live.Width + x]++;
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
                nav.CopyGround(live, x, y);
                if (live.OccupancyCount(x, y) > others[i])
                    nav.Occupy(x, y, true);
                if (layer == SimWorld.SurfaceLayer && IsDug(world, x, y))
                    cells[i] = Trench;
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
            if (world.Find(unit.Id) == null && Sees(unit))
                RemoveAt(i);
        }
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

    /// <summary>Puts a building's cells on the known grid, or takes them off.</summary>
    private void Mark(in SiteBuilding building, bool stands)
    {
        var nav = Nav(building.Layer);
        for (var i = 0; i < building.Footprint.Count; i++)
            nav.Occupy(building.Footprint[i].X, building.Footprint[i].Y, stands);
        if (building.Works && nav.InBounds(building.Anchor.X, building.Anchor.Y))
            _works[building.Anchor.Y * nav.Width + building.Anchor.X] += stands ? 1 : -1;
    }

    /// <summary>Copies the ground, the trenches and the beams of the layer's cells in sight.</summary>
    private void FollowCells(SimWorld world, int layer)
    {
        var live = world.NavFor(layer);
        var nav = Nav(layer);
        var cells = _cells[layer];
        var surface = layer == SimWorld.SurfaceLayer;
        if (surface)
        {
            MarkKnownBeams(world, live);
            world.TrenchOrders(_trenchOrders);
        }

        var visible = world.VisionFor(layer).VisibleMasks;
        var bit = 1 << Player;
        for (var i = 0; i < cells.Length; i++)
        {
            if ((visible[i] & bit) == 0)
                continue;
            int x = i % live.Width, y = i / live.Width;
            nav.CopyGround(live, x, y);
            if (!surface)
                continue;
            var beam = _beams[i];
            if (beam != ((cells[i] & Beam) != 0))
                nav.Occupy(x, y, beam);
            cells[i] = (byte)((beam ? Beam : 0) | (IsDug(world, x, y) ? Trench : 0));
        }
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
/// anchor cell as a wall segment or bridge piece.
/// </summary>
internal readonly record struct SiteBuilding(Unit Unit, UnitStats Stats, int Owner, int Layer, (int X, int Y) Anchor, int Heading,
    IReadOnlyList<(int X, int Y)> Footprint, int Level, bool Works);
