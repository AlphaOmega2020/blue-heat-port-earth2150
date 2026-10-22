using Earth2150.Core;
using EarthTool.MSH.Assets;
using Godot;

namespace Earth2150.Rendering;

/// <summary>
/// Converts a decoded static MSH into a Godot node tree. Each source object becomes a Node3D (so turrets, rotors and
/// animated parts can be driven individually) holding one MeshInstance3D whose surfaces are its material partitions.
/// </summary>
public static class MeshFactory
{
    public const string RotorMeta = "e2150_rotor";
    public const string BarrelMeta = "e2150_barrel";
    /// <summary>Bit mask (bit 0 = MI1) of attachment markers carried by a part; attached meshes hang off these parts.</summary>
    public const string MarkerMeta = "e2150_markers";
    /// <summary>On a mesh root: id of its <see cref="MeshAnimationData"/> (baked frame animation, see <see cref="MeshAnimation"/>).</summary>
    public const string AnimationMeta = "e2150_anim";
    /// <summary>On an animated part: index into <see cref="MeshAnimationData.Parts"/> of its mesh root.</summary>
    public const string AnimationPartMeta = "e2150_anim_part";

    public static Node3D Build(StaticMeshAsset asset)
    {
        var root = new Node3D();
        var animation = MeshAnimationData.Create(asset);
        AddSourceObject(root, asset.RootSourceObject, isRoot: true, animation);
        if (animation.Parts.Count > 0 || animation.RootOffsets != null)
            root.SetMeta(AnimationMeta, animation.Register());
        return root;
    }

    private static void AddSourceObject(Node3D parent, StaticSourceObject source, bool isRoot, MeshAnimationData animation)
    {
        var node = parent;
        if (!isRoot && source.StaticRenderObjects.Count > 0)
        {
            var head = source.StaticRenderObjects[0];
            node = new Node3D { Name = "Part", Transform = LocalTransform(head) };
            if (animation.AddPart(head) is var part and >= 0)
                node.SetMeta(AnimationPartMeta, part);
            var flags = head.KnownFlags;
            if (flags.HasFlag(StaticRenderObjectFlags.Rotor))
                node.SetMeta(RotorMeta, true);
            if (flags.HasFlag(StaticRenderObjectFlags.Barrel))
                node.SetMeta(BarrelMeta, true);
            parent.AddChild(node);
            node.Owner = parent.Owner ?? parent;
        }

        var mesh = new ArrayMesh();
        var markers = 0;
        foreach (var renderObject in source.StaticRenderObjects)
        {
            AddSurface(mesh, renderObject);
            markers |= (int)(renderObject.ObjectFlags >> 12) & 0xF; // MI1..MI4 = 0x1000..0x8000
        }

        if (markers != 0)
            node.SetMeta(MarkerMeta, node.HasMeta(MarkerMeta) ? (int)node.GetMeta(MarkerMeta) | markers : markers);

        if (mesh.GetSurfaceCount() > 0)
        {
            var instance = new MeshInstance3D { Name = "Mesh", Mesh = mesh };
            node.AddChild(instance);
            instance.Owner = node.Owner ?? node;
        }

        foreach (var child in source.Children)
            AddSourceObject(node, child, isRoot: false, animation);
    }

    /// <summary>Static pose of a nested part: first translation-track frame (or pivot), then matrix and scale frame 0.</summary>
    private static Transform3D LocalTransform(StaticRenderObject head) => MeshAnimationData.Pose(head, 0);

    private static void AddSurface(ArrayMesh mesh, StaticRenderObject renderObject)
    {
        if (renderObject.RenderVertices.Count == 0 || renderObject.Triangles.Count == 0)
            return;

        var count = renderObject.RenderVertices.Count;
        var positions = new Vector3[count];
        var normals = new Vector3[count];
        var uvs = new Vector2[count];
        for (var i = 0; i < count; i++)
        {
            var v = renderObject.RenderVertices[i];
            positions[i] = GameSpace.FromMsh(v.Position);
            normals[i] = GameSpace.FromMsh(v.Normal).Normalized();
            uvs[i] = new Vector2(v.TextureCoordinate.X, v.TextureCoordinate.Y);
        }

        var indices = new List<int>(renderObject.Triangles.Count * 3);
        foreach (var t in renderObject.Triangles)
        {
            if (t.Vertex0 >= count || t.Vertex1 >= count || t.Vertex2 >= count)
                continue;
            // GameSpace.FromMsh is a rotation of EarthTool's decoded space: the stored order turns counter-clockwise, and
            // Godot's front faces are clockwise.
            indices.Add(t.Vertex0);
            indices.Add(t.Vertex2);
            indices.Add(t.Vertex1);
        }

        var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = positions;
        arrays[(int)Mesh.ArrayType.Normal] = normals;
        arrays[(int)Mesh.ArrayType.TexUV] = uvs;
        arrays[(int)Mesh.ArrayType.Index] = indices.ToArray();
        // Tangents for the normal maps derived from the textures (MaterialFactory.ApplyMaps).
        var tool = new SurfaceTool();
        tool.CreateFromArrays(arrays);
        tool.GenerateTangents();
        var committed = tool.CommitToArrays();
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, committed);
        MeshBatcher.Remember(mesh, mesh.GetSurfaceCount() - 1, committed); // merging (MeshBatcher) without GPU read-back

        var texturePath = System.Text.Encoding.ASCII.GetString(renderObject.TexturePathBytes.ToArray());
        mesh.SurfaceSetMaterial(mesh.GetSurfaceCount() - 1, GameAssets.GetMeshMaterial(texturePath));
    }
}
