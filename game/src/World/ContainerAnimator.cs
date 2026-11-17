using Earth2150.Core;
using Earth2150.Rendering;
using Earth2150.Simulation.Units;
using EarthTool.PAR.Models;
using Godot;

namespace Earth2150.World;

/// <summary>
/// Shows ED's container cycle (Simulation SimWorld.Containers) on a model: the container and the crane of a mine or refinery
/// (class B of the mesh) or the grabber on a transporter (class C of the grabber's mesh, the rules' AnimContainer ranges).
/// The container stands with its base on the MI1 mark of the part that moves it; the mark lies in the part's own space, and
/// the SS1 slot gives the same point in the model and the container's heading. Its IN offset is not used, unlike a
/// sub-weapon's: measured in the QA run, the crane's end and the grabber meet at the hand-over within 0.01 cells on the ground
/// and 0.12 in height, which puts the base on the ramp (0.11) and on the transporter's rear deck (0.19), while the IN offset
/// of 0.32 would sink it into both. Frames follow the simulation's ticks, one frame a tick as in the original.
/// </summary>
public sealed class ContainerAnimator
{
    /// <summary>The rules' container (the mines' ContainerId).</summary>
    private const string ContainerEntity = "CONTAINER";

    private readonly Unit _unit;
    private readonly MeshAnimation? _animation;
    private readonly int _class;
    private readonly ContainerTransporter? _grabber;
    private readonly Node3D? _container;
    private int _frame = -1, _tick;

    private ContainerAnimator(Unit unit, MeshAnimation? animation, int animationClass, ContainerTransporter? grabber, Node3D? container)
    {
        _unit = unit;
        _animation = animation;
        _class = animationClass;
        _grabber = grabber;
        _container = container;
    }

    /// <summary>The container is on show here (QA).</summary>
    public bool ContainerShown => _container is { Visible: true };

    /// <summary>The crane's or grabber's frame (QA).</summary>
    public int Frame => _frame;

    /// <summary>Where the container stands or would stand now, in the world (QA).</summary>
    public Vector3? ContainerPosition => _container?.GlobalPosition;

    /// <summary>The animator of a transporter, mine or refinery that works with containers, or null for any other model.</summary>
    public static ContainerAnimator? For(Unit unit, Node3D model)
    {
        if (model.HasMeta(SimulationView.ConstructionSiteMeta))
            return null;
        if (unit.Stats.Harvest is { Mode: HarvestMode.Carry })
            return OfGrabber(unit, model);
        // A mod's mine or refinery without a crane animation still shows its container, it just does not move.
        if (unit.Stats.Structure is not ({ Role: StructureRole.Mine } or { Role: StructureRole.Refinery, Sluice: false }))
            return null;
        var mesh = GameAssets.Rules.Find(unit.TypeId.Split('#')[0].Trim())?.Mesh;
        return new ContainerAnimator(unit, MeshAnimation.Of(model), UnitAnimator.ClassB, null, Hang(model, mesh));
    }

    private static ContainerAnimator? OfGrabber(Unit unit, Node3D model)
    {
        foreach (var child in model.GetChildren())
        {
            if (child is not Node3D turret || !turret.IsInGroup(UnitComposer.TurretGroup))
                continue;
            foreach (var part in turret.GetChildren())
            {
                if (part is Node3D root && GameAssets.Rules.Find(root.Name) is { Model: ContainerTransporter grabber } entity &&
                    MeshAnimation.Of(root) is { } animation)
                    return new ContainerAnimator(unit, animation, UnitAnimator.ClassC, grabber, Hang(root, entity.Mesh));
            }
        }

        return null;
    }

    /// <summary>Hangs a hidden container on the part of <paramref name="root"/> with the MI1 mark.</summary>
    private static Node3D? Hang(Node3D root, string? mesh)
    {
        var part = MarkedPart(root);
        var info = mesh != null ? GameAssets.GetMeshInfo($"meshes\\{mesh}.msh") : null;
        if (part == null || info?.Attachments[MeshInfo.FirstMarker] is not { } mark)
            return null;
        var path = $"meshes\\{GameAssets.Rules.Find(ContainerEntity)?.Mesh ?? "NERCONT"}.msh";
        if (GameAssets.InstantiateMesh(path) is not { } container)
            return null;
        container.Name = "Container";
        container.Rotation = new Vector3(0, info.Attachments[MeshInfo.FirstMuzzle]?.Yaw ?? 0, 0);
        container.Position = mark.Position;
        container.Visible = false;
        part.AddChild(container);
        return container;
    }

    private static Node3D? MarkedPart(Node3D root)
    {
        foreach (var node in root.FindChildren("*", nameof(Node3D), recursive: true, owned: false))
        {
            if (node is Node3D part && part.HasMeta(MeshFactory.MarkerMeta) && ((int)part.GetMeta(MeshFactory.MarkerMeta) & 1) != 0)
                return part;
        }

        return null;
    }

    /// <summary>Called while the model shows detail, with the simulation's tick.</summary>
    public void Update(int tick)
    {
        var frame = _grabber != null ? GrabberFrame(_grabber, tick) : CraneFrame();
        _tick = tick;
        if (frame != _frame)
        {
            _frame = frame;
            _animation?.SetFrame(_class, frame);
        }

        // On a mine the container waits on the crane; on a refinery it is there while the crane takes it in; a transporter carries it.
        var shown = _grabber != null || _unit.Stats.Structure?.Role == StructureRole.Mine ? _unit.Containers > 0 : _unit.CraneTicks > 0;
        if (_container != null && _container.Visible != shown)
            _container.Visible = shown;
    }

    /// <summary>
    /// A new container starts the crane from frame 0 (0x4260A0, 0x423850); it stops on its last frame and stays there until
    /// the next container. The frame comes from the simulation alone, so a crane that ran off screen shows where it stands;
    /// only one that never ran (nothing shown yet, no container) is at frame 0.
    /// </summary>
    private int CraneFrame()
    {
        var last = System.Math.Max((_animation?.Length(_class) ?? 1) - 1, 0);
        if (_unit.CraneTicks > 0)
            return System.Math.Clamp(last + 1 - _unit.CraneTicks, 0, last);
        return _frame > 0 || _unit.Containers > 0 ? last : 0;
    }

    /// <summary>
    /// The grabber loads with its down range, then its up range, and unloads with the same ranges backwards (0x45BFC0-0x45C0E0):
    /// it rests on the last frame of the up range with a container, on the first of the down range without. Ordered away in
    /// between, it goes back to rest.
    /// </summary>
    private int GrabberFrame(ContainerTransporter g, int tick)
    {
        var left = _unit.GrabTicks;
        switch (_unit.Harvest, _unit.Grab)
        {
            case (HarvestState.Loading, GrabPhase.ToHandOver):
                return g.AnimContainerDownEnd - left;
            case (HarvestState.Loading, GrabPhase.AtHandOver):
                return g.AnimContainerDownEnd;
            case (HarvestState.Loading, GrabPhase.FromHandOver):
                return g.AnimContainerUpEnd - left;
            case (HarvestState.Unloading, GrabPhase.ToHandOver):
                return g.AnimContainerUpStart + left;
            case (HarvestState.Unloading, GrabPhase.AtHandOver):
                return g.AnimContainerUpStart;
            case (HarvestState.Unloading, GrabPhase.FromHandOver):
                return g.AnimContainerDownStart + left;
        }

        var rest = _unit.Containers > 0 ? g.AnimContainerUpEnd : g.AnimContainerDownStart;
        if (_frame < 0)
            return rest;
        var step = System.Math.Max(tick - _tick, 0);
        return _frame < rest ? System.Math.Min(_frame + step, rest) : System.Math.Max(_frame - step, rest);
    }
}
