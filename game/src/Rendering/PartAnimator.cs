using Godot;

namespace Earth2150.Rendering;

/// <summary>Drives procedural part motion (rotors) for every mesh registered with it, in the world's time.</summary>
public partial class PartAnimator : Node
{
    /// <summary>
    /// Radians per second: 21/256 of a turn per tick at full speed, as in the original (0x4A7EF0 adds the rotor's speed, at
    /// most 126, divided by 6 to an angle byte every tick).
    /// </summary>
    private const float RotorSpeed = Mathf.Tau * 21f / 256f * MeshAnimationData.FramesPerSecond;

    private readonly List<Node3D> _rotors = [];

    public override void _Ready() => ProcessPriority = MeshAnimation.AfterWorldPriority;

    /// <summary>
    /// Finds rotor parts under <paramref name="model"/> (marked by <see cref="MeshFactory"/>) and animates them, and
    /// attaches a <see cref="MeshAnimation"/> to every mesh with baked frame animation (class A loops start by themselves).
    /// </summary>
    public void Register(Node3D model)
    {
        MeshAnimation.AttachAll(model);
        foreach (var node in model.FindChildren("*", nameof(Node3D), recursive: true, owned: false))
        {
            if (node is Node3D part && part.HasMeta(MeshFactory.RotorMeta))
                _rotors.Add(part);
        }
    }

    public override void _Process(double delta)
    {
        var angle = RotorSpeed * (float)MeshAnimation.WorldDelta(delta);
        if (angle <= 0f)
            return; // the world stands still
        _rotors.RemoveAll(r => !IsInstanceValid(r));
        foreach (var rotor in _rotors)
            rotor.RotateObjectLocal(Vector3.Up, angle);
    }
}
