using Godot;
using NVector3 = System.Numerics.Vector3;
using NMatrix4x4 = System.Numerics.Matrix4x4;

namespace Earth2150.Core;

/// <summary>
/// Conversion between original game space and Godot space.
/// <para>
/// <b>Game space</b> is left-handed with X/Y on the ground (X east, Y south on the map) and Z up; 1 unit = 1 terrain
/// cell. Godot is right-handed Y-up, so game (x, y, z) maps to Godot (x, z, y): east = +X, south = +Z, up = +Y. The
/// handedness change cancels the axis swap, so nothing is mirrored.
/// </para>
/// <para>
/// <b>Model space</b> (MSH files) is game space at a mesh's native orientation (MIS heading 64): +X is the model's front
/// (east), +Y its right side (south), +Z up. The engine uses the stored values as they are: it rotates a local point by
/// the owner's heading and adds it to the owner's map position (EarthTool MSH_FORMAT.md, spot terrain light formula).
/// Raw MSH records (attachments, cannon vectors, lights, matrix tracks) therefore go through <see cref="ToGodot(float, float, float)"/>.
/// </para>
/// <para>
/// <b>EarthTool's decoded MSH</b> data negates Y (vertex positions and normals, translation tracks, pivots, effect child
/// translations; EarthTool's docs call the stored form "(x, -y, z)" of its source models). Such vectors go through
/// <see cref="FromMsh"/>, which undoes the negation: decoded (x, y, z) → Godot (x, z, −y), the same basis as EarthTool's
/// own glTF export. It is a proper rotation of EarthTool's right-handed decoded space, so the stored triangle order
/// becomes counter-clockwise in Godot and <c>MeshFactory</c> reverses it (Godot's front faces are clockwise).
/// </para>
/// <para>
/// Verified against the original data (2026-10-16): level-placed ED/neutral wall corners connect to their neighbours
/// only in this convention (423 of 431 vs 0 with decoded Y as south), bridge end railings face outwards (324
/// of 324 vs 0), weapon mount headings point away from the model centre, and the world map on the start-screen and
/// campaign globes (NEXSTART, NEXEARTH*) reads correctly from outside (mirrored with decoded Y as south).
/// </para>
/// </summary>
public static class GameSpace
{
    /// <summary>A game-space (or raw MSH record) vector to Godot.</summary>
    public static Vector3 ToGodot(NVector3 v) => new(v.X, v.Z, v.Y);

    /// <summary>A game-space (or raw MSH record) vector to Godot.</summary>
    public static Vector3 ToGodot(float x, float y, float z) => new(x, z, y);

    /// <summary>A vector decoded by EarthTool's MSH reader (Y negated, see the class remarks) to Godot.</summary>
    public static Vector3 FromMsh(NVector3 v) => new(v.X, v.Z, -v.Y);

    /// <summary>Converts a row-vector game matrix (translation in M41..M43) to a Godot transform.</summary>
    public static Transform3D ToGodot(NMatrix4x4 m)
    {
        // Row-vector rows are the images of the game basis vectors; swap Y/Z on both the basis index and components.
        var x = new Vector3(m.M11, m.M13, m.M12);
        var y = new Vector3(m.M31, m.M33, m.M32);
        var z = new Vector3(m.M21, m.M23, m.M22);
        return new Transform3D(new Basis(x, y, z), new Vector3(m.M41, m.M43, m.M42));
    }
}
