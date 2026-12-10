using Earth2150.Core;
using Earth2150.Simulation.Units;
using Godot;

namespace Earth2150.Debug;

/// <summary>
/// What the scenarios check about a unit's model (issue #125): the player's colour on its painted surfaces, and the mesh
/// it is built from.
/// </summary>
public partial class QaDriver
{
    /// <summary>
    /// Checks that a unit's model has painted surfaces and that they wear the colour of its <see cref="Unit.ColorOwner"/>.
    /// Colour 0 (yellow) is what a model wears without any player's colour: it proves nothing and only prints a note.
    /// </summary>
    private void CheckColour(string name, Unit unit)
    {
        var frame = GameAssets.ColorFrameOf(unit.ColorOwner);
        if (frame == 0)
        {
            GD.Print($"QA NOTE {_scenario}: {name}: not checked, player {unit.ColorOwner} has colour 0");
            return;
        }

        var problem = ColourProblem(unit, out var painted);
        Check(name, problem == null && painted > 0, problem ?? $"{unit.TypeId}, {painted} painted surfaces, colour {frame}");
    }

    /// <summary>Checks the colour of every own building and vehicle that has a painted surface.</summary>
    private void CheckOwnColours(string name)
    {
        var frame = GameAssets.ColorFrameOf(_player);
        if (frame == 0)
        {
            GD.Print($"QA NOTE {_scenario}: {name}: not checked, player {_player} has colour 0");
            return;
        }

        var types = new SortedSet<string>(StringComparer.Ordinal);
        var problems = new List<string>();
        foreach (var unit in _world.Units)
        {
            if (unit.Owner != _player || !unit.IsAlive)
                continue;
            var problem = ColourProblem(unit, out var painted);
            if (painted > 0)
                types.Add(unit.TypeId);
            if (problem != null)
                problems.Add(problem);
        }

        Check(name, types.Count > 0 && problems.Count == 0,
            problems.Count > 0 ? $"{problems.Count} wrong: {string.Join("; ", problems.Distinct())}" : $"colour {frame}: {string.Join(", ", types)}");
    }

    /// <summary>What is wrong with the colour of a unit's painted surfaces (UnitComposer.ApplyPlayer), or null.</summary>
    private string? ColourProblem(Unit unit, out int painted)
    {
        painted = 0;
        if (_view.ViewOf(unit.Id)?.Model is not { } model)
            return $"{unit.TypeId} has no model";
        var frame = GameAssets.ColorFrameOf(unit.ColorOwner);
        string? problem = null;
        foreach (var instance in MeshesOf(model))
        {
            for (var s = 0; s < instance.Mesh.GetSurfaceCount(); s++)
            {
                var own = instance.Mesh.SurfaceGetMaterial(s);
                var texture = own?.ResourceName ?? "";
                if (!texture.Contains("sidecolor"))
                    continue;
                painted++;
                var expected = GameAssets.GetMeshMaterial(texture.Contains("sidecolorb") ? @"textures\sidecolorb.tex" : @"textures\sidecolor.tex", frame);
                if ((instance.GetSurfaceOverrideMaterial(s) ?? own) != expected)
                    problem = $"{unit.TypeId} does not wear colour {frame}";
            }
        }

        return problem;
    }

    /// <summary>
    /// Checks that a unit is drawn with the mesh of this name. Named here and not looked up as the view does, and compared
    /// as a resource: every model of a mesh shares it, while the model's node is named after the unit's type.
    /// </summary>
    private void CheckMesh(string name, Unit? unit, string mesh)
    {
        var expected = GameAssets.InstantiateMesh($"meshes\\{mesh}.msh");
        var shown = unit != null && _view.ViewOf(unit.Id)?.Model is { } model ? MeshesOf(model).FirstOrDefault()?.Mesh : null;
        Check(name, shown != null && expected != null && shown == MeshesOf(expected).FirstOrDefault()?.Mesh, $"{unit?.TypeId ?? "no such unit"}, expected {mesh}");
        expected?.Free();
    }

    private static IEnumerable<MeshInstance3D> MeshesOf(Node3D model) =>
        model.FindChildren("*", nameof(MeshInstance3D), recursive: true, owned: false).OfType<MeshInstance3D>().Where(m => m.Mesh != null);
}
