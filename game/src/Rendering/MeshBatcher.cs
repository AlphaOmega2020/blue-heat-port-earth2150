using Godot;

namespace Earth2150.Rendering;

/// <summary>
/// Render batching of game models (see GameAssets.InstantiateMesh): the geometry of rigid parts is merged into the
/// mesh of the nearest part that can move on its own (the mesh root, an animated part or a rotor), and surfaces that
/// share a material become one surface. A model then draws with one MeshInstance3D per moving piece instead of one per
/// MSH part, which cuts culling, shadow casters and draw calls. This mostly helps buildings and scenery: most parts of
/// units are animated (walker legs, recoiling barrels), and those are drawn merged only at far zoom (World/FarModels).
/// <para>
/// The look is unchanged: vertices keep their positions, normals and tangents, materials stay the shared instances
/// (side colours and banners are applied afterwards by name, see UnitComposer.ApplyPlayer), and the merged mesh's
/// bounds are the union of the parts' bounds. Part nodes stay as empty nodes when they carry metadata (attachment
/// markers) or children, so lookups by name, markers and the animation parts keep working.
/// </para>
/// <para>Off with <c>--no-mesh-batching</c> (A/B comparisons); exports (<c>--export-glb</c>) always use the original parts.</para>
/// </summary>
public static class MeshBatcher
{
    public static bool Enabled { get; set; } = !OS.GetCmdlineUserArgs().Contains("--no-mesh-batching");

    /// <summary>CPU copy of a surface's arrays (reading them back from the mesh would wait for the GPU).</summary>
    private sealed record SurfaceData(Vector3[] Positions, Vector3[] Normals, float[] Tangents, Vector2[] Uvs, int[] Indices);

    private static readonly Dictionary<(ulong Mesh, int Surface), SurfaceData> Surfaces = new();

    /// <summary>
    /// Keeps the arrays of a surface just added to <paramref name="mesh"/> (see <see cref="MeshFactory"/>), so merging
    /// never reads them back from the GPU.
    /// </summary>
    public static void Remember(ArrayMesh mesh, int surface, Godot.Collections.Array arrays)
    {
        if (arrays[(int)Mesh.ArrayType.Vertex].VariantType == Variant.Type.Nil || arrays[(int)Mesh.ArrayType.Normal].VariantType == Variant.Type.Nil ||
            arrays[(int)Mesh.ArrayType.Tangent].VariantType == Variant.Type.Nil || arrays[(int)Mesh.ArrayType.TexUV].VariantType == Variant.Type.Nil ||
            arrays[(int)Mesh.ArrayType.Index].VariantType == Variant.Type.Nil)
            return;
        Surfaces[(mesh.GetInstanceId(), surface)] = new SurfaceData(arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array(),
            arrays[(int)Mesh.ArrayType.Normal].AsVector3Array(), arrays[(int)Mesh.ArrayType.Tangent].AsFloat32Array(),
            arrays[(int)Mesh.ArrayType.TexUV].AsVector2Array(), arrays[(int)Mesh.ArrayType.Index].AsInt32Array());
    }

    private static SurfaceData Read(ArrayMesh mesh, int surface)
    {
        if (Surfaces.TryGetValue((mesh.GetInstanceId(), surface), out var data))
            return data;
        var arrays = mesh.SurfaceGetArrays(surface);
        data = new SurfaceData(arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array(), arrays[(int)Mesh.ArrayType.Normal].AsVector3Array(),
            arrays[(int)Mesh.ArrayType.Tangent].AsFloat32Array(), arrays[(int)Mesh.ArrayType.TexUV].AsVector2Array(),
            arrays[(int)Mesh.ArrayType.Index].AsInt32Array());
        Surfaces[(mesh.GetInstanceId(), surface)] = data;
        return data;
    }

    private sealed class Group
    {
        public required Material? Material;
        public readonly List<Vector3> Positions = [];
        public readonly List<Vector3> Normals = [];
        public readonly List<float> Tangents = [];
        public readonly List<Vector2> Uvs = [];
        public readonly List<int> Indices = [];
    }

    /// <summary>Merges the rigid parts of a mesh template (built by <see cref="MeshFactory"/>) in place.</summary>
    public static void MergeRigidParts(Node3D root)
    {
        MergeAnchor(root);
        Prune(root);
    }

    /// <summary>Parts that move relative to their parent: baked frame animation or a rotor.</summary>
    private static bool IsAnchor(Node3D part) => part.HasMeta(MeshFactory.AnimationPartMeta) || part.HasMeta(MeshFactory.RotorMeta);

    private static void MergeAnchor(Node3D anchor)
    {
        var sources = new List<(MeshInstance3D Instance, Transform3D ToAnchor)>();
        var nested = new List<Node3D>();
        Gather(anchor, Transform3D.Identity, sources, nested);
        if (sources.Count > 1 || sources.Count == 1 && NeedsMerge(sources[0].Instance))
            Replace(anchor, sources);
        foreach (var part in nested)
            MergeAnchor(part);
    }

    private static void Gather(Node3D node, Transform3D toAnchor, List<(MeshInstance3D, Transform3D)> sources, List<Node3D> nested)
    {
        foreach (var child in node.GetChildren())
        {
            switch (child)
            {
                case MeshInstance3D instance:
                    if (CanMerge(instance, allowOverrides: false))
                        sources.Add((instance, toAnchor * instance.Transform));
                    break;
                case Node3D part when IsAnchor(part):
                    nested.Add(part);
                    break;
                case Node3D part:
                    Gather(part, toAnchor * part.Transform, sources, nested);
                    break;
            }
        }
    }

    /// <summary>
    /// A plain MeshFactory mesh: triangles with position, normal, tangent, UV and index arrays only (no skinning or
    /// vertex colours, as glTF replacements may have), and unless <paramref name="allowOverrides"/>, no material overrides.
    /// </summary>
    public static bool CanMerge(MeshInstance3D instance, bool allowOverrides)
    {
        if (instance.Mesh is not ArrayMesh mesh || mesh.GetBlendShapeCount() > 0 || instance.Skin != null ||
            !allowOverrides && (instance.MaterialOverride != null || instance.MaterialOverlay != null))
            return false;
        for (var s = 0; s < mesh.GetSurfaceCount(); s++)
        {
            if (mesh.SurfaceGetPrimitiveType(s) != Mesh.PrimitiveType.Triangles || !allowOverrides && instance.GetSurfaceOverrideMaterial(s) != null)
                return false;
            const Mesh.ArrayFormat needed = Mesh.ArrayFormat.FormatVertex | Mesh.ArrayFormat.FormatNormal | Mesh.ArrayFormat.FormatTangent |
                                            Mesh.ArrayFormat.FormatTexUV | Mesh.ArrayFormat.FormatIndex;
            const Mesh.ArrayFormat extra = Mesh.ArrayFormat.FormatColor | Mesh.ArrayFormat.FormatTexUV2 | Mesh.ArrayFormat.FormatBones |
                                           Mesh.ArrayFormat.FormatWeights | Mesh.ArrayFormat.FormatCustom0 | Mesh.ArrayFormat.FormatCustom1 |
                                           Mesh.ArrayFormat.FormatCustom2 | Mesh.ArrayFormat.FormatCustom3;
            var format = mesh.SurfaceGetFormat(s);
            if ((format & needed) != needed || (format & extra) != 0)
                return false;
        }

        return true;
    }

    /// <summary>A single mesh is rebuilt only if it has several surfaces with the same material.</summary>
    private static bool NeedsMerge(MeshInstance3D instance)
    {
        var mesh = instance.Mesh;
        var materials = new HashSet<Material?>();
        for (var s = 0; s < mesh.GetSurfaceCount(); s++)
        {
            if (!materials.Add(mesh.SurfaceGetMaterial(s)))
                return true;
        }

        return false;
    }

    private static void Replace(Node3D anchor, List<(MeshInstance3D Instance, Transform3D ToAnchor)> sources)
    {
        var merged = Merge(sources);
        foreach (var (instance, _) in sources)
        {
            instance.GetParent().RemoveChild(instance);
            instance.Free();
        }

        var replacement = new MeshInstance3D { Name = "Mesh", Mesh = merged };
        anchor.AddChild(replacement);
        anchor.MoveChild(replacement, 0);
        replacement.Owner = anchor.Owner ?? anchor;
    }

    /// <summary>
    /// One mesh from several mesh instances placed at <c>ToRoot</c>: one surface per material in effect (surface
    /// override, else material override, else the mesh's own), with the bounds of the separate instances.
    /// Instances must pass <see cref="CanMerge"/>.
    /// </summary>
    public static ArrayMesh Merge(IReadOnlyList<(MeshInstance3D Instance, Transform3D ToRoot)> sources)
    {
        var groups = new List<Group>();
        Aabb? bounds = null;
        foreach (var (instance, toAnchor) in sources)
        {
            var mesh = (ArrayMesh)instance.Mesh;
            var box = toAnchor * mesh.GetAabb();
            bounds = bounds is { } b ? b.Merge(box) : box;
            var normalBasis = toAnchor.Basis.Inverse().Transposed();
            var mirrored = toAnchor.Basis.Determinant() < 0;
            for (var s = 0; s < mesh.GetSurfaceCount(); s++)
            {
                var material = instance.GetSurfaceOverrideMaterial(s) ?? instance.MaterialOverride ?? mesh.SurfaceGetMaterial(s);
                var group = groups.Find(g => g.Material == material);
                if (group == null)
                    groups.Add(group = new Group { Material = material });

                var (positions, normals, tangents, uvs, indices) = Read(mesh, s);
                var offset = group.Positions.Count;
                for (var i = 0; i < positions.Length; i++)
                {
                    group.Positions.Add(toAnchor * positions[i]);
                    group.Normals.Add((normalBasis * normals[i]).Normalized());
                    var tangent = (toAnchor.Basis * new Vector3(tangents[i * 4], tangents[i * 4 + 1], tangents[i * 4 + 2])).Normalized();
                    group.Tangents.Add(tangent.X);
                    group.Tangents.Add(tangent.Y);
                    group.Tangents.Add(tangent.Z);
                    group.Tangents.Add(mirrored ? -tangents[i * 4 + 3] : tangents[i * 4 + 3]);
                    group.Uvs.Add(uvs[i]);
                }

                for (var i = 0; i + 2 < indices.Length; i += 3)
                {
                    // A mirroring transform turns the winding around; swap two corners to keep the front faces.
                    group.Indices.Add(offset + indices[i]);
                    group.Indices.Add(offset + (mirrored ? indices[i + 2] : indices[i + 1]));
                    group.Indices.Add(offset + (mirrored ? indices[i + 1] : indices[i + 2]));
                }
            }
        }

        var merged = new ArrayMesh();
        foreach (var group in groups)
        {
            var arrays = new Godot.Collections.Array();
            arrays.Resize((int)Mesh.ArrayType.Max);
            arrays[(int)Mesh.ArrayType.Vertex] = group.Positions.ToArray();
            arrays[(int)Mesh.ArrayType.Normal] = group.Normals.ToArray();
            arrays[(int)Mesh.ArrayType.Tangent] = group.Tangents.ToArray();
            arrays[(int)Mesh.ArrayType.TexUV] = group.Uvs.ToArray();
            arrays[(int)Mesh.ArrayType.Index] = group.Indices.ToArray();
            merged.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
            merged.SurfaceSetMaterial(merged.GetSurfaceCount() - 1, group.Material);
            Remember(merged, merged.GetSurfaceCount() - 1, arrays);
        }

        // Same bounds as the separate parts (selection rings, health bars and light rigs measure the model with them).
        if (bounds is { } union)
            merged.CustomAabb = union;
        return merged;
    }

    /// <summary>Removes rigid part nodes left without geometry, children or metadata (fewer nodes to propagate).</summary>
    private static void Prune(Node3D node)
    {
        foreach (var child in node.GetChildren())
        {
            if (child is not Node3D part || child is VisualInstance3D)
                continue;
            Prune(part);
            if (part.GetChildCount() == 0 && part.GetMetaList().Count == 0 && part.GetGroups().Count == 0)
            {
                node.RemoveChild(part);
                part.Free();
            }
        }
    }
}
