using Earth2150.Core;
using Earth2150.Effects;
using Earth2150.Formats.Par;
using Earth2150.Rendering;
using Earth2150.Simulation;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Units;
using Godot;

namespace Earth2150.World;

/// <summary>
/// Models of builder works (see the simulation's SimWorld.Works): ED wall segments take the variant of the original
/// levels from their neighbours (EDWALL0-5: post, end, straight, corner, T, cross), UCS walls are single blocks. Sites
/// show the original construction animations (WallCopulaId: EDANIMWALLn, EDANIMBRIDGEn, ...) driven by build
/// progress. Bridge pieces sit at one deck height per bridge and, once finished, lay that deck over their cell in the
/// <see cref="TerrainRenderer"/> so units drive over it. LC laser-fence towers draw the WLASER beams to linked towers.
/// </summary>
public static class WorksVisuals
{
    /// <summary>Model for a works unit, or null for everything else (see SimulationView.DefaultModel).</summary>
    public static Node3D? Create(Unit unit) => unit.Stats.Works switch
    {
        WorksKind.Wall => new WallModel(unit),
        WorksKind.Bridge => new BridgePieceModel(unit),
        WorksKind.LaserWall => new LaserTowerModel(unit),
        _ => null,
    };

    /// <summary>Godot yaw of a MIS heading (256 per turn, clockwise from north; 64 = a mesh's native orientation).</summary>
    public static float Yaw(int misHeading) => -BinaryAngle.ToRadians(LevelLoader.SimHeading(misHeading));

    // ------------------------------------------------------------------ ED wall variants

    /// <summary>Neighbour bits of a wall cell: north (−y) 1, east 2, south 4, west 8.</summary>
    public const int North = 1, East = 2, South = 4, West = 8;

    /// <summary>
    /// ED wall variant and MIS heading for the walls around a cell, as the original levels place them: 0 post (no
    /// neighbour), 1 end, 2 straight, 3 corner, 4 T, 5 cross. At heading 64 (native) the end connects west, the
    /// corner north and west, the T north, south and west; each 64 more turns them a quarter clockwise. The meshes
    /// have exactly these arms (EDBW3 reaches −X and the model's left, north; see GameSpace), so level-placed and
    /// built walls connect.
    /// </summary>
    public static (int Variant, int MisHeading) WallVariant(int neighbours)
    {
        switch (neighbours & 15)
        {
            case 0:
                return (0, 64);
            case North | South:
                return (2, 0);
            case East | West:
                return (2, 64);
            case 15:
                return (5, 64);
        }

        var count = System.Numerics.BitOperations.PopCount((uint)(neighbours & 15));
        var (variant, native) = count switch
        {
            1 => (1, West),
            2 => (3, North | West),
            _ => (4, North | South | West),
        };
        var mask = native;
        for (var turn = 0; turn < 4; turn++)
        {
            if (mask == (neighbours & 15))
                return (variant, (64 + 64 * turn) & 255);
            mask = ((mask << 1) | (mask >> 3)) & 15; // a quarter turn clockwise: N→E→S→W
        }

        return (variant, 64);
    }

    /// <summary>
    /// The variant entities of a wall type: EDWALL0 has five siblings EDWALL1-5 (consecutive type ids); other walls
    /// (UCSWALL) have a single look.
    /// </summary>
    public static IReadOnlyList<ParEntity> WallVariants(string type)
    {
        var rules = GameAssets.Rules;
        if (rules.Find(type) is not { } first)
            return [];
        var stem = first.Name.TrimEnd('0', '1', '2', '3', '4', '5', '6', '7', '8', '9');
        if (stem == first.Name)
            return [first];
        var list = new List<ParEntity> { first };
        for (var i = 1; i < 6; i++)
        {
            if (rules.FindByTypeId(first.TypeId + (uint)i) is not { } next || next.Name != stem + i)
                return [first];
            list.Add(next);
        }

        return list;
    }

    /// <summary>Mesh of an entity, or of its construction animation (WallCopulaId) for a site.</summary>
    public static string? MeshOf(ParEntity entity, bool site)
    {
        if (site && entity.Model is EarthTool.PAR.Models.Passive { WallCopulaId: { Length: > 0 } copula } && GameAssets.Rules.Find(copula)?.Mesh is { } siteMesh)
            return siteMesh;
        return entity.Mesh;
    }

    /// <summary>Drives a site mesh's construction animation (MSH class C) by build progress.</summary>
    public static void ShowProgress(Node3D mesh, Unit unit)
    {
        if (MeshAnimation.Of(mesh) is not { } animation || !animation.HasTracks(2))
            return;
        var fraction = Mathf.Clamp(unit.BuildProgress.ToFloat() / Math.Max(unit.Stats.BuildTicks, 1), 0f, 1f);
        animation.SetFrame(2, fraction * Math.Max(animation.Length(2) - 1, 0));
    }

    // ------------------------------------------------------------------ scene lookups

    /// <summary>The simulation a works model belongs to (model → UnitView → SimulationView).</summary>
    public static SimWorld? WorldOf(Node node)
    {
        for (var parent = node.GetParent(); parent != null; parent = parent.GetParent())
        {
            if (parent is SimulationView view)
                return view.World;
        }

        return null;
    }

    /// <summary>The terrain next to a node: a sibling of the node or of one of its ancestors.</summary>
    public static TerrainRenderer? TerrainOf(Node node)
    {
        for (var parent = node.GetParent(); parent != null; parent = parent.GetParent())
        {
            foreach (var child in parent.GetChildren())
            {
                if (child is TerrainRenderer terrain)
                    return terrain;
            }
        }

        return null;
    }

    // ------------------------------------------------------------------ bridges

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<SimWorld, Dictionary<int, float>> DeckCache = new();

    /// <summary>
    /// Deck height of a built bridge, shared by all its pieces: level with its higher shore end (on the original maps the
    /// deck matches the end cells' terrain), and at least 0.35 above the water it spans (the lowest clearance there).
    /// </summary>
    public static float DeckHeight(SimWorld world, TerrainRenderer terrain, Unit piece)
    {
        var job = world.WorksJobOf(piece.Id);
        var decks = DeckCache.GetValue(world, _ => new Dictionary<int, float>());
        if (job != null && decks.TryGetValue(job.Id, out var cached))
            return cached;

        var cells = (job?.Sites.Select(world.Find).Where(u => u != null).Select(u => u!.Position.Cell) ?? [piece.Position.Cell]).ToList();
        var deck = DeckHeight(cells, world.Nav.IsWater, terrain.VertexHeight, (x, y) => terrain.SampleWater(x + 0.5f, y + 0.5f));
        if (job != null)
            decks[job.Id] = deck;
        return deck;
    }

    /// <summary>Deck height over bridge cells (see the overload above) from terrain vertex heights and cell water levels.</summary>
    public static float DeckHeight(IReadOnlyCollection<(int X, int Y)> cells, Func<int, int, bool> isWater, Func<int, int, float> vertexHeight,
        Func<int, int, float> waterLevel)
    {
        float shore = float.MinValue, water = float.MinValue;
        foreach (var (x, y) in cells)
        {
            water = Mathf.Max(water, waterLevel(x, y));
            if (isWater(x, y))
                continue;
            // The cell's mean height: on the flat shores of the original maps that is the highest corner, and steep
            // banks don't lift the whole bridge.
            shore = Mathf.Max(shore, (vertexHeight(x, y) + vertexHeight(x + 1, y) + vertexHeight(x, y + 1) + vertexHeight(x + 1, y + 1)) / 4);
        }

        var deck = Mathf.Max(shore, water + 0.35f);
        return deck > float.MinValue / 2 ? deck : cells.Count > 0 ? vertexHeight(cells.First().X, cells.First().Y) : 0f;
    }
}

/// <summary>An ED/UCS wall segment; ED segments re-pick their variant whenever their neighbours change.</summary>
public partial class WallModel : Node3D
{
    private readonly Unit _unit;
    private readonly bool _site;
    private SimWorld? _world;
    private Node3D? _mesh;
    private (int Variant, int Heading) _shown = (-1, 0);
    private double _recheck;

    public WallModel(Unit unit)
    {
        _unit = unit;
        _site = unit.UnderConstruction;
        Name = unit.TypeId;
        // Swapped for the finished segment by SimulationView when construction completes.
        if (_site)
            SetMeta(SimulationView.ConstructionSiteMeta, true);
    }

    public WallModel() => _unit = null!; // required by Godot for script instancing

    public override void _Ready()
    {
        _world = WorksVisuals.WorldOf(this);
        Refresh();
    }

    public override void _Process(double delta)
    {
        _recheck -= delta;
        if (_recheck <= 0)
        {
            _recheck = 0.25;
            Refresh();
        }

        if (_site && _mesh != null)
            WorksVisuals.ShowProgress(_mesh, _unit);
    }

    private void Refresh()
    {
        var variants = WorksVisuals.WallVariants(_unit.TypeId);
        if (variants.Count == 0)
            return;
        var shown = (0, 64);
        if (variants.Count > 1 && _world != null)
        {
            var (x, y) = _unit.Position.Cell;
            var neighbours = 0;
            foreach (var (dx, dy, bit) in new[] { (0, -1, WorksVisuals.North), (1, 0, WorksVisuals.East), (0, 1, WorksVisuals.South), (-1, 0, WorksVisuals.West) })
            {
                if (_world.WorksAt(x + dx, y + dy) is { Stats.Works: WorksKind.Wall } other && other.TypeId == _unit.TypeId)
                    neighbours |= bit;
            }

            shown = WorksVisuals.WallVariant(neighbours);
        }

        if (_mesh != null && shown == _shown)
            return;
        _shown = shown;
        _mesh?.QueueFree();
        _mesh = WorksVisuals.MeshOf(variants[shown.Item1], _site) is { } name ? GameAssets.InstantiateMesh($"meshes\\{name}.msh") : null;
        if (_mesh == null)
            return;
        _mesh.Rotation = new Vector3(0, WorksVisuals.Yaw(shown.Item2), 0);
        UnitComposer.ApplyPlayer(_mesh, _unit.Owner, UnitComposer.FactionOf(_unit.TypeId));
        AddChild(_mesh);
    }
}

/// <summary>
/// A bridge piece at its bridge's deck height (the unit itself stands on the terrain or, once finished, on the deck it
/// lays over its cell).
/// </summary>
public partial class BridgePieceModel : Node3D
{
    private readonly Unit _unit;
    private readonly bool _site;
    private Node3D? _mesh;
    private TerrainRenderer? _terrain;
    private float _deck;
    private bool _laid;

    public BridgePieceModel(Unit unit)
    {
        _unit = unit;
        _site = unit.UnderConstruction;
        Name = unit.TypeId;
        if (_site)
            SetMeta(SimulationView.ConstructionSiteMeta, true);
        if (GameAssets.Rules.Find(unit.TypeId) is { } entity && WorksVisuals.MeshOf(entity, _site) is { } mesh)
            _mesh = GameAssets.InstantiateMesh($"meshes\\{mesh}.msh");
        if (_mesh == null)
            return;
        UnitComposer.ApplyPlayer(_mesh, unit.Owner, UnitComposer.FactionOf(unit.TypeId));
        AddChild(_mesh);
    }

    public BridgePieceModel() => _unit = null!; // required by Godot for script instancing

    public override void _Ready()
    {
        _terrain = WorksVisuals.TerrainOf(this);
        if (WorksVisuals.WorldOf(this) is not { } world || _terrain == null)
            return;
        _deck = WorksVisuals.DeckHeight(world, _terrain, _unit);
        if (_site)
            return;
        var (x, y) = _unit.Position.Cell;
        _terrain.SetDeck(x, y, _deck);
        _laid = true;
    }

    public override void _ExitTree()
    {
        if (!_laid || _terrain == null || !IsInstanceValid(_terrain))
            return;
        var (x, y) = _unit.Position.Cell;
        _terrain.SetDeck(x, y, null);
        _laid = false;
    }

    public override void _Process(double delta)
    {
        if (_mesh == null || _terrain == null)
            return;
        // The view stands on the terrain (sites) or the deck (finished); the mesh origin is the deck surface.
        _mesh.Position = new Vector3(0, _deck - GlobalPosition.Y, 0);
        if (_site)
            WorksVisuals.ShowProgress(_mesh, _unit);
    }
}

/// <summary>Deck of a bridge placed by a level (MIS bridge record): lays its height over the cell like built pieces.</summary>
public partial class BridgeDeck : Node
{
    private TerrainRenderer? _terrain;

    public int X { get; init; }
    public int Y { get; init; }
    public float Height { get; init; }

    public override void _Process(double delta)
    {
        // Level objects are loaded before the terrain exists, so the deck is laid on the first frame.
        _terrain = WorksVisuals.TerrainOf(this);
        _terrain?.SetDeck(X, Y, Height);
        SetProcess(_terrain == null);
    }

    public override void _ExitTree()
    {
        if (_terrain != null && IsInstanceValid(_terrain))
            _terrain.SetDeck(X, Y, null);
    }
}

/// <summary>An LC laser-fence tower; draws the laser beams (WLASER → PYLASERLC) to the towers it is linked to.</summary>
public partial class LaserTowerModel : Node3D
{
    private const string BeamMesh = "PYLASERLC";
    /// <summary>Beam emitter heights on the tower (LCBW attachments 4 and 5).</summary>
    private static readonly float[] DefaultEmitters = [0.38f, 0.69f];

    private readonly Unit _unit;
    private readonly Dictionary<int, List<EffectInstance>> _beams = new();
    /// <summary>Partners with an active link, and partners whose beams go: rebuilt at every check, kept to avoid allocating.</summary>
    private readonly HashSet<int> _active = new();
    private readonly List<int> _gone = new();
    private SimWorld? _world;
    private SimulationView? _view;
    /// <summary>This tower's view (the model's ancestor), and whether its fog state was frozen at the last frame.</summary>
    private UnitView? _ownView;
    private bool _wasFrozen, _fogNoted;
    private double _recheck;

    public LaserTowerModel(Unit unit)
    {
        _unit = unit;
        Name = unit.TypeId;
        var entity = GameAssets.Rules.Find(unit.TypeId);
        if (GameAssets.InstantiateMesh($"meshes\\{entity?.Mesh ?? unit.TypeId}.msh") is not { } mesh)
            return;
        UnitComposer.ApplyPlayer(mesh, unit.Owner, ParFaction.LC);
        AddChild(mesh);
    }

    public LaserTowerModel() => _unit = null!; // required by Godot for script instancing

    public override void _Ready()
    {
        _world = WorksVisuals.WorldOf(this);
        for (var parent = GetParent(); parent != null && _view == null; parent = parent.GetParent())
        {
            _ownView ??= parent as UnitView;
            _view = parent as SimulationView;
        }
    }

    public override void _Process(double delta)
    {
        if (_world == null || _view == null)
            return;
        // When this tower goes out of sight or comes back (seen here in the frame the presenter froze or thawed its view, or
        // the next), its beams and those of the towers that open a link to it are brought up to the fence's state at once,
        // so that out of sight they keep what was last seen, not a state of up to 0.2 s before (the check's interval).
        // A new model only notes its view's state: a post built or linked out of sight shows no beam until it is seen.
        var frozen = _ownView is { FogFrozen: true };
        if (!_fogNoted)
            (_fogNoted, _wasFrozen) = (true, frozen);
        else if (frozen != _wasFrozen)
        {
            _wasFrozen = frozen;
            SyncWithPartners();
        }

        if (_unit.UnderConstruction)
            return;
        _recheck -= delta;
        if (_recheck > 0)
            return;
        _recheck = 0.2;
        Recheck(livePartner: NoPartner);
    }

    private const int NoPartner = -1;

    /// <summary>Whether this tower draws beams to a partner (QA).</summary>
    internal bool HasBeamTo(int partner) => _beams.ContainsKey(partner);

    /// <summary>This tower's sight changed: brings its own beams and its partners' beams to it to the fence's live state.</summary>
    private void SyncWithPartners()
    {
        if (_world == null || _view == null)
            return;
        Recheck(livePartner: _unit.Id);
        var links = _world.LaserLinks;
        for (var i = 0; i < links.Count; i++)
        {
            if (links[i].TowerB == _unit.Id && _view.ViewOf(links[i].TowerA)?.Model is LaserTowerModel opener)
                opener.Recheck(livePartner: _unit.Id);
        }
    }

    /// <summary>
    /// Fog of war: whether the beam to a partner stays as the local player last saw it, because both towers are out of
    /// sight (hidden or remembered as last seen, <see cref="UnitView.FogFrozen"/>). A beam with one end in sight follows
    /// the fence, so a beam switched on or off out of sight neither shows nor vanishes (it changes when an end is seen
    /// again). A partner whose view is gone was seen to go (or never seen), so its beam follows the fence too. Without
    /// fog no view is frozen. <paramref name="livePartner"/> is a tower whose sight just changed: its beams follow the
    /// fence once (this tower's own id: all of them).
    /// </summary>
    private bool KeepsLastSeen(int partner, int livePartner) =>
        livePartner != _unit.Id && partner != livePartner && _ownView is { FogFrozen: true }
        && _view?.ViewOf(partner) is { FogFrozen: true };

    private void Recheck(int livePartner)
    {
        if (_world == null || _view == null || _unit.UnderConstruction)
            return;

        // This tower draws the beams of links it opens (TowerA); each beam runs to the partner's emitters.
        // Index loop and reused sets: a foreach over the IReadOnlyList would box its enumerator every check.
        _active.Clear();
        var links = _world.LaserLinks;
        for (var i = 0; i < links.Count; i++)
        {
            var link = links[i];
            if (link.TowerA != _unit.Id || !link.Active || _view.ViewOf(link.TowerB) is not { } partner)
                continue;
            _active.Add(link.TowerB);
            if (_beams.ContainsKey(link.TowerB) || KeepsLastSeen(link.TowerB, livePartner))
                continue;
            var beams = new List<EffectInstance>();
            foreach (var height in Emitters())
            {
                var beam = EffectFactory.Create(BeamMesh, new EffectOptions { Loop = true, Lights = false, Sparks = false });
                if (beam == null)
                    continue;
                beam.LoopDelay = 0f;
                AddChild(beam);
                beam.Position = new Vector3(0, height, 0);
                beam.SetTargetGlobal(partner.GlobalPosition + new Vector3(0, height, 0));
                beams.Add(beam);
            }

            _beams[link.TowerB] = beams;
        }

        _gone.Clear();
        foreach (var partner in _beams.Keys)
        {
            if (!_active.Contains(partner) && !KeepsLastSeen(partner, livePartner))
                _gone.Add(partner);
        }

        for (var i = 0; i < _gone.Count; i++)
        {
            foreach (var beam in _beams[_gone[i]])
                beam.QueueFree();
            _beams.Remove(_gone[i]);
        }
    }

    private float[] Emitters()
    {
        var mesh = GameAssets.Rules.Find(_unit.TypeId)?.Mesh ?? _unit.TypeId;
        var info = GameAssets.GetMeshInfo($"meshes\\{mesh}.msh");
        return info?.Attachments[4] is { } low && info.Attachments[5] is { } high ? [low.Position.Y, high.Position.Y] : DefaultEmitters;
    }
}
