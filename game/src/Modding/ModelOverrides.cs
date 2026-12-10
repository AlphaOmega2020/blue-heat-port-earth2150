using Godot;

namespace Earth2150.Modding;

/// <summary>
/// Replacement models (e.g. upgraded Blender models) that override original meshes by name.
/// Layout: &lt;mods root&gt;/&lt;mod name&gt;/meshes/&lt;MESH&gt;.glb (or .gltf). Mods roots, in priority order:
/// --mods=DIR, user://mods, and the repository's mods/ folder during development.
///
/// Convention: overrides use the remake's space, i.e. glTF Y-up with the model's front and map north exactly as in a
/// file produced by <see cref="ExportGlb"/> (since 2026-10-16 unmirrored, the same axes as EarthTool's glTF export; see
/// GameSpace). Start from an export, edit in Blender (glTF import/export with +Y up), and keep part node names so
/// turrets/rotors keep working.
/// </summary>
public static class ModelOverrides
{
    private static readonly List<string> Roots = [];
    private static readonly Dictionary<string, string?> Index = new(StringComparer.OrdinalIgnoreCase);

    public static void Initialize(string? extraRoot)
    {
        Roots.Clear();
        Index.Clear();
        foreach (var root in new[] { extraRoot, ProjectSettings.GlobalizePath("user://mods"), ProjectSettings.GlobalizePath("res://../mods") })
        {
            if (!string.IsNullOrWhiteSpace(root) && Directory.Exists(root))
                Roots.Add(Path.GetFullPath(root));
        }

        foreach (var root in Roots)
        {
            foreach (var mod in Directory.GetDirectories(root).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
            {
                var meshes = Path.Combine(mod, "meshes");
                if (!Directory.Exists(meshes))
                    continue;
                foreach (var file in Directory.GetFiles(meshes))
                {
                    var ext = Path.GetExtension(file).ToLowerInvariant();
                    if (ext is ".glb" or ".gltf")
                        Index.TryAdd(Path.GetFileNameWithoutExtension(file), file);
                }
            }
        }

        if (Index.Count > 0)
            GD.Print($"Model overrides: {Index.Count} from {string.Join(", ", Roots)}");
    }

    /// <summary>Whether a mod replaces this mesh. False once the replacement has failed to load: the original is shown then.</summary>
    public static bool Has(string meshName) => Index.TryGetValue(meshName, out var path) && path != null;

    /// <summary>Loads the override for a mesh name (without extension), or null.</summary>
    public static Node3D? Load(string meshName)
    {
        if (!Index.TryGetValue(meshName, out var path) || path == null)
            return null;

        var document = new GltfDocument();
        var state = new GltfState();
        var error = document.AppendFromFile(path, state);
        if (error != Error.Ok)
        {
            GD.PushWarning($"Override {path}: {error}");
            Index[meshName] = null;
            return null;
        }

        var scene = document.GenerateScene(state);
        // A file whose root is the mesh itself (Godot's own export of a single mesh): the colours and the far model look for
        // meshes below a model's root, where the original's models have them.
        if (scene is MeshInstance3D mesh)
        {
            var root = new Node3D { Name = mesh.Name };
            root.AddChild(mesh);
            return root;
        }

        if (scene is Node3D model)
            return model;

        GD.PushWarning($"Override {path}: no 3D scene");
        scene?.Free();
        Index[meshName] = null;
        return null;
    }

    /// <summary>Writes a model node tree to a .glb (textures embedded) as a starting point for artists.</summary>
    public static Error ExportGlb(Node3D model, string path)
    {
        var document = new GltfDocument();
        var state = new GltfState();
        var error = document.AppendFromScene(model, state);
        return error != Error.Ok ? error : document.WriteToFilesystem(state, path);
    }
}
