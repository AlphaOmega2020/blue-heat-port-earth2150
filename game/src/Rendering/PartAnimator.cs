using Godot;

namespace Earth2150.Rendering;

/// <summary>Drives procedural part motion (rotors) for every mesh registered with it.</summary>
public partial class PartAnimator : Node
{
    [Export] public float RotorSpeed = 14f; // radians per second

    private readonly List<Node3D> _rotors = [];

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
        var angle = RotorSpeed * (float)delta;
        _rotors.RemoveAll(r => !IsInstanceValid(r));
        foreach (var rotor in _rotors)
            rotor.RotateObjectLocal(Vector3.Up, angle);
    }
}
