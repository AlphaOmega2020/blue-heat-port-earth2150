using Godot;

namespace Earth2150.Rendering;

/// <summary>
/// Advances every <see cref="MeshAnimation"/> once per frame from one node (created by the first animation that enters
/// the tree, a child of the root that survives scene changes). Hundreds of animated meshes in a big battle each paid a
/// script <c>_Process</c> call that cost more than their animation; this keeps it to one.
/// </summary>
public partial class MeshAnimationDriver : Node
{
    public override void _Ready() => ProcessPriority = MeshAnimation.AfterWorldPriority;

    public override void _Process(double delta) => MeshAnimation.ProcessAll(delta);
}
