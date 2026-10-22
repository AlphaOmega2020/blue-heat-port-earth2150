using System.Numerics;
using Earth2150.Formats.Msh;
using Earth2150.Formats.Wd;
using EarthTool.MSH.Assets;

namespace Earth2150.Probe;

/// <summary>
/// Animation-track analysis of static meshes (commands <c>mshanim NAME</c> and <c>mshanimscan [PREFIX]</c>):
/// header lengths per class A..D and, per render object, its class, track counts and how much each track moves.
/// </summary>
internal static class MshAnim
{
    public static void Dump(GameFileSystem fs, string path, bool frames)
    {
        if (MeshDecoder.Decode(fs.ReadFramed(path)).Value is not StaticMeshAsset mesh)
        {
            Console.WriteLine($"{path}: not a static mesh");
            return;
        }

        var l = mesh.CommonBaseHeader.AnimationLengths;
        Console.WriteLine($"{path}: lengths A={l.A} B={l.B} C={l.C} D={l.D}");
        var index = 0;

        void Walk(StaticSourceObject node, int depth)
        {
            foreach (var o in node.StaticRenderObjects)
            {
                var tex = System.Text.Encoding.ASCII.GetString(o.TexturePathBytes.ToArray());
                Console.WriteLine($"{new string(' ', depth * 2)}#{index++} '{tex}' flags=0x{o.ObjectFlags:X} class={o.AnimationClassValue} pivot={Fmt(o.Pivot)} {Describe(o)}");
                if (frames)
                    PrintFrames(o, depth);
            }

            foreach (var child in node.Children)
                Walk(child, depth + 1);
        }

        Walk(mesh.RootSourceObject, 0);
    }

    public static void Scan(GameFileSystem fs, string prefix)
    {
        foreach (var entry in fs.List("meshes\\", ".msh"))
        {
            var name = Path.GetFileNameWithoutExtension(entry.Name);
            if (!name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                continue;
            if (MeshDecoder.Decode(entry.Archive.ReadFramed(entry)).Value is not StaticMeshAsset mesh)
                continue;

            var l = mesh.CommonBaseHeader.AnimationLengths;
            var classes = new List<string>();
            for (var c = 0; c < 4; c++)
            {
                var objects = mesh.StaticRenderObjectSequence.Where(o => o.AnimationClassValue == c && (o.ObjectFlags & 0x800) != 0).ToList();
                var moving = objects.Where(o => Moves(o)).ToList();
                if (objects.Count == 0)
                    continue;
                var kinds = string.Join("", moving.Select(Kind).Distinct().OrderBy(k => k));
                classes.Add($"{(char)('A' + c)}:{moving.Count}/{objects.Count}{(kinds.Length > 0 ? "(" + kinds + ")" : "")}");
            }

            if (l.A + l.B + l.C + l.D == 0 && classes.Count == 0)
                continue;
            foreach (var o in mesh.StaticRenderObjectSequence.Where(o => (o.ObjectFlags & 0x800) != 0 && Moves(o)))
            {
                var t = o.AnimationTracks;
                var len = new[] { l.A, l.B, l.C, l.D }[o.AnimationClassValue & 3];
                var last = Math.Max(len - 1, 0);
                var dt = t.TranslationFrames.Count > last ? Vector3.Distance(t.TranslationFrames[last], t.TranslationFrames[0]) : 0;
                var dr = t.Matrices.Count > last ? AngleDeg(t.Matrices[last], t.Matrices[0]) : 0;
                Console.WriteLine($"  END {name} class {o.AnimationClassValue}: last frame {last} vs 0: dT={dt:0.###} dR={dr:0.#}");
            }

            foreach (var o in mesh.StaticRenderObjectSequence.Where(o => (o.ObjectFlags & 0xF00) is 0xC00 or 0xA00 && Moves(o)))
                Console.WriteLine($"  {name}: {((o.ObjectFlags & 0x400) != 0 ? "rotor" : "barrel")} part with moving tracks {Kind(o)} class {o.AnimationClassValue}");
            var root = mesh.RootSourceObject.StaticRenderObjects.FirstOrDefault();
            var rootKind = root != null && (root.ObjectFlags & 0x800) == 0 ? Kind(root) : "";
            Console.WriteLine($"{name,-12} len {l.A,3} {l.B,3} {l.C,3} {l.D,3}   moving/nested per class: {string.Join("  ", classes)}" +
                              (rootKind.Length > 0 ? $"   root[{(char)('A' + root!.AnimationClassValue)}]:{rootKind}" : ""));
        }
    }

    private static bool Moves(StaticRenderObject o) => Kind(o).Length > 0;

    /// <summary>Letters for the tracks that actually change: T translation, R rotation (matrix), S scale.</summary>
    private static string Kind(StaticRenderObject o)
    {
        var t = o.AnimationTracks;
        var kind = "";
        if (t.TranslationFrames.Count > 1 && t.TranslationFrames.Max(p => Vector3.Distance(p, t.TranslationFrames[0])) > 1e-3f)
            kind += "T";
        if (t.Matrices.Count > 1 && t.Matrices.Max(m => MatrixDelta(m, t.Matrices[0])) > 1e-3f)
            kind += "R";
        if (t.ScaleFrames.Count > 1 && t.ScaleFrames.Max(s => Vector3.Distance(s, t.ScaleFrames[0])) > 1e-3f)
            kind += "S";
        return kind;
    }

    private static string Describe(StaticRenderObject o)
    {
        var t = o.AnimationTracks;
        var text = $"tracks(s/t/m)={t.ScaleFrames.Count}/{t.TranslationFrames.Count}/{t.Matrices.Count}";
        if (t.TranslationFrames.Count > 1)
            text += $" dT={t.TranslationFrames.Max(p => Vector3.Distance(p, t.TranslationFrames[0])):0.###}";
        if (t.Matrices.Count > 1)
        {
            var angles = t.Matrices.Select(m => AngleDeg(m, t.Matrices[0])).ToList();
            text += $" dR={angles.Max():0.#}deg";
            var originShift = t.Matrices.Max(m => new Vector3(m.M41 - t.Matrices[0].M41, m.M42 - t.Matrices[0].M42, m.M43 - t.Matrices[0].M43).Length());
            if (originShift > 1e-4f)
                text += $" matrixOrigin={originShift:0.###}";
        }

        if (t.ScaleFrames.Count > 1)
            text += $" dS={t.ScaleFrames.Max(s => Vector3.Distance(s, t.ScaleFrames[0])):0.###} s0={Fmt(t.ScaleFrames[0])}";
        return text;
    }

    private static void PrintFrames(StaticRenderObject o, int depth)
    {
        var t = o.AnimationTracks;
        var count = Math.Max(t.TranslationFrames.Count, Math.Max(t.Matrices.Count, t.ScaleFrames.Count));
        var pad = new string(' ', depth * 2 + 4);
        for (var f = 0; f < count; f++)
        {
            var line = $"{pad}f{f,3}";
            if (f < t.TranslationFrames.Count)
                line += $" T={Fmt(t.TranslationFrames[f])}";
            if (f < t.Matrices.Count)
            {
                var m = t.Matrices[f];
                line += $" R=[{m.M11:0.##} {m.M12:0.##} {m.M13:0.##} | {m.M21:0.##} {m.M22:0.##} {m.M23:0.##} | {m.M31:0.##} {m.M32:0.##} {m.M33:0.##} | {m.M41:0.##} {m.M42:0.##} {m.M43:0.##}] a={AngleDeg(m, t.Matrices[0]):0.#}";
            }

            if (f < t.ScaleFrames.Count)
                line += $" S={Fmt(t.ScaleFrames[f])}";
            Console.WriteLine(line);
        }
    }

    private static float MatrixDelta(Matrix4x4 a, Matrix4x4 b) =>
        MathF.Abs(a.M11 - b.M11) + MathF.Abs(a.M12 - b.M12) + MathF.Abs(a.M13 - b.M13) +
        MathF.Abs(a.M21 - b.M21) + MathF.Abs(a.M22 - b.M22) + MathF.Abs(a.M23 - b.M23) +
        MathF.Abs(a.M31 - b.M31) + MathF.Abs(a.M32 - b.M32) + MathF.Abs(a.M33 - b.M33);

    /// <summary>Rotation angle between the 3x3 parts of two matrices (degrees).</summary>
    private static float AngleDeg(Matrix4x4 a, Matrix4x4 b)
    {
        // trace(A * B^T) = 1 + 2 cos(theta) for pure rotations.
        var trace = a.M11 * b.M11 + a.M12 * b.M12 + a.M13 * b.M13 +
                    a.M21 * b.M21 + a.M22 * b.M22 + a.M23 * b.M23 +
                    a.M31 * b.M31 + a.M32 * b.M32 + a.M33 * b.M33;
        return MathF.Acos(Math.Clamp((trace - 1) / 2, -1f, 1f)) * 180f / MathF.PI;
    }

    private static string Fmt(Vector3 v) => $"({v.X:0.###}, {v.Y:0.###}, {v.Z:0.###})";
}

/// <summary>
/// <c>mshanimfeet NAME CLASS</c>: per frame, the model-space position of each leaf part's lowest rest vertex, composed
/// through the hierarchy exactly like the original renderer (scale, matrix, translation, parent). Shows which frame
/// ranges are walk cycles (a grounded foot sliding backwards = forward walking).
/// </summary>
internal static class MshAnimFeet
{
    public static void Run(GameFileSystem fs, string path, int animationClass)
    {
        if (MeshDecoder.Decode(fs.ReadFramed(path)).Value is not StaticMeshAsset mesh)
            return;

        var leaves = new List<(List<StaticRenderObject> Chain, Vector3 Low)>();

        void Walk(StaticSourceObject node, List<StaticRenderObject> chain)
        {
            var here = chain;
            if (node.StaticRenderObjects.Count > 0 && (node.StaticRenderObjects[0].ObjectFlags & 0x800) != 0)
                here = [.. chain, node.StaticRenderObjects[0]];
            if (node.Children.Count == 0 && here.Count > 0)
            {
                var low = node.StaticRenderObjects.SelectMany(o => o.RenderVertices).Select(v => v.Position).OrderBy(p => p.Z).FirstOrDefault();
                leaves.Add((here, low));
            }

            foreach (var child in node.Children)
                Walk(child, here);
        }

        Walk(mesh.RootSourceObject, []);
        var frames = new[] { mesh.CommonBaseHeader.AnimationLengths.A, mesh.CommonBaseHeader.AnimationLengths.B, mesh.CommonBaseHeader.AnimationLengths.C, mesh.CommonBaseHeader.AnimationLengths.D }[animationClass];
        Console.WriteLine($"{path}: class {animationClass} length {frames}, {leaves.Count} leaf chains (x forward, z up; game units)");
        for (var f = 0; f < frames; f++)
        {
            var line = $"f{f,3}";
            foreach (var (chain, low) in leaves)
            {
                var p = low;
                for (var i = chain.Count - 1; i >= 0; i--)
                    p = Apply(chain[i], f, p);
                // Root body offset (the root record's own translation track; not applied by the original renderer).
                var rootTrack = mesh.RootSourceObject.StaticRenderObjects.FirstOrDefault()?.AnimationTracks.TranslationFrames;
                if (rootTrack is { Count: > 0 })
                    p += rootTrack[Math.Min(f, rootTrack.Count - 1)] - rootTrack[0];
                line += $"  ({p.X,6:0.000} {p.Y,6:0.000} {p.Z,6:0.000})";
            }

            Console.WriteLine(line);
        }
    }

    private static Vector3 Apply(StaticRenderObject o, int frame, Vector3 p)
    {
        var t = o.AnimationTracks;
        if (t.ScaleFrames.Count > 0)
            p *= t.ScaleFrames[Math.Min(frame, t.ScaleFrames.Count - 1)];
        if (t.Matrices.Count > 0)
            p = Vector3.Transform(p, t.Matrices[Math.Min(frame, t.Matrices.Count - 1)]);
        p += t.TranslationFrames.Count > 0 ? t.TranslationFrames[Math.Min(frame, t.TranslationFrames.Count - 1)] : o.Pivot;
        return p;
    }
}
