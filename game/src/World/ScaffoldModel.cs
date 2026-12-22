using Earth2150.Core;
using Earth2150.Formats.Par;
using Earth2150.Rendering;
using Earth2150.Simulation.Units;
using Godot;

namespace Earth2150.World;

/// <summary>
/// The model of a UCS construction site: the scaffold its rules name (<see cref="ParScaffold"/>), a dome that closes over the
/// site, stands while the work goes on and opens again, and the building in it, hidden until the work is done. In Earth2150.exe
/// the scaffold is an object of its own and the building is put on the map when the work ends (0x427D80, 0x42B470); here
/// both are one model from the start, so fog, layers, picking and the swap for the finished building treat the site as any other.
/// </summary>
public partial class ScaffoldModel : Node3D
{
    private const int ClassC = 2;
    private readonly Node3D _dome, _building;
    /// <summary>The dome's motion; null for a mod's dome without a class C animation, which stands until the work is done and is hidden then.</summary>
    private readonly MeshAnimation? _motion;
    private readonly DomeTicks _ticks;
    private readonly int _work, _lastFrame;
    private float _frame;

    /// <summary>
    /// Size of the site for its frame, health bar and pick point (<see cref="SelectionRing.Measure"/>): the closed dome and the building
    /// together, whatever phase the site is in when it is measured.
    /// </summary>
    internal (float Radius, float Top, Vector2 Centre, Vector2 Half) Size { get; }

    private ScaffoldModel(Node3D dome, Node3D building, UnitStats stats)
    {
        _dome = dome;
        _building = building;
        _ticks = new DomeTicks(stats.Structure?.DomeClosingTicks ?? 0, stats.Structure?.DomeOpeningTicks ?? 0);
        _work = stats.WorkTicks;
        AddChild(dome);
        AddChild(building);
        if (MeshAnimation.Of(dome) is { } motion && motion.HasTracks(ClassC))
        {
            _motion = motion;
            _lastFrame = Math.Max(motion.Length(ClassC) - 1, 0);
            // Present writes only changes, so the pose a site is first shown in (seen mid-work) must already be the closed one.
            _frame = _ticks.FrameAt(_ticks.Closing, _work, _lastFrame);
            motion.Pose(ClassC, _frame);
        }

        Size = SelectionRing.Measure(this, structure: true);
        building.Visible = false;
        SetMeta(SimulationView.ConstructionSiteMeta, true);
    }

    public ScaffoldModel() => _dome = _building = null!; // required by Godot for script instancing

    /// <summary>The model of a site, or null when its rules name no scaffold (ED, LC) or a mesh cannot be loaded.</summary>
    internal static ScaffoldModel? Create(Unit unit)
    {
        var rules = GameAssets.Rules;
        if (ParScaffold.Of(rules, rules.Find(unit.TypeId.Split('#')[0].Trim())) is not { } scaffold)
            return null;
        if (GameAssets.InstantiateMesh($"meshes\\{scaffold.Mesh ?? scaffold.Name}.msh") is not { } dome)
            return null;
        if (UnitComposer.Compose(unit.TypeId) is not { } building)
        {
            dome.Free();
            return null;
        }

        var model = new ScaffoldModel(dome, building, unit.Stats) { Name = "Scaffold" };
        UnitComposer.ApplyPlayer(model, unit.ColorOwner, ParFaction.UCS);
        return model;
    }

    /// <summary>
    /// Shows the site after <paramref name="progress"/> ticks (between two ticks a fraction): the dome's frame and whether the
    /// building stands in it. Writes only what changes.
    /// </summary>
    internal void Present(float progress)
    {
        var done = progress >= _work;
        if (_building.Visible != done)
            _building.Visible = done;
        if (_motion == null)
        {
            if (_dome.Visible == done)
                _dome.Visible = !done;
            return;
        }

        var frame = _ticks.FrameAt(progress, _work, _lastFrame);
        if (frame == _frame)
            return;
        _frame = frame;
        _motion.SetFrame(ClassC, frame);
    }

    /// <summary>The frame the dome's animation stands on, and whether the building in it is shown (QA).</summary>
    internal (float Frame, bool Building) Shown => (_motion?.GetFrame(ClassC) ?? 0f, _building.Visible);

    /// <summary>The dome, whose parts the class C animation moves (QA: its drawn pose).</summary>
    internal Node3D Dome => _dome;
}
