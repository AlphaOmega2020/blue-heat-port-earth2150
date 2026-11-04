using Earth2150.Core;
using Earth2150.Formats.Msh;
using EarthTool.MSH.Assets;
using Godot;

namespace Earth2150.Rendering;

/// <summary>One of a mesh's 49 attachment records, in Godot space relative to the mesh root.</summary>
/// <param name="Yaw">Godot yaw (radians) of the record's heading (game heading 0 = +X, turning towards +Y = the model's right).</param>
/// <param name="YawHalfRange">Turret traverse limit, 256 units per turn; 128 = unrestricted.</param>
/// <param name="Heading">Raw heading byte, 256 units per turn (game heading 0 = +X).</param>
public readonly record struct MeshAttachment(Vector3 Position, float Yaw, int YawHalfRange, int Heading);

/// <summary>Gameplay-relevant metadata of a static mesh beyond its geometry.</summary>
public sealed class MeshInfo
{
    // Runtime attachment indices (see third_party/EarthTool/docs/MSH_FORMAT.md, "Game attachment consumers").
    public const int FirstCannon = 0;
    public const int FirstMarker = 4; // MI1..MI4
    public const int FirstMuzzle = 8; // SS1..SS4
    public const int Loading1 = 20; // TR1: where vehicles load or unload containers at a mine, refinery or transport base
    public const int Loading2 = 21; // TR2: the second loading point (ED's mine, refinery and transport base)
    public const int LoadingAir = 22; // TR3: the loading point of aircraft (above the first two)
    public const int FirstHitTarget = 24; // HT1..HT4: where shots at the entity aim
    public const int Interface = 44; // IN: child alignment offset
    public const int Center = 45; // CE
    public const int Production = 46; // PR: where a production building makes a unit (inside)
    public const int Move = 47; // MV: where the new unit drives to, in front of the door
    public const int Landing = 48; // LN: a landing zone's pad

    public required MeshAttachment?[] Attachments { get; init; }

    /// <summary>Full-precision visible positions of the four weapon mounts (null if unused).</summary>
    public required Vector3?[] CannonPositions { get; init; }

    /// <summary>Static spot and omni lights (headlights, floodlights), see <see cref="MeshLights"/>.</summary>
    public MeshLight[] Lights { get; init; } = [];

    /// <summary>The map cells the mesh occupies per heading (the header's rotated 4×4 occupancy descriptors).</summary>
    public MeshFootprint? Footprint { get; init; }

    /// <summary>Frames of the animation classes A..D (the header's lengths).</summary>
    public int[] AnimationLengths { get; init; } = new int[4];

    public static MeshInfo From(StaticMeshAsset mesh)
    {
        var header = mesh.CommonBaseHeader;
        var table = header.AttachmentTable.ToArray();
        var attachments = new MeshAttachment?[table.Length / 8];
        for (var i = 0; i < attachments.Length; i++)
        {
            var x = BitConverter.ToInt16(table, i * 8);
            if (x == short.MinValue)
                continue;
            // Model space (see GameSpace) in 8.8 fixed point, as the engine uses it.
            var y = BitConverter.ToInt16(table, i * 8 + 2) / 256f;
            var z = BitConverter.ToInt16(table, i * 8 + 4) / 256f;
            var heading = table[i * 8 + 6];
            attachments[i] = new MeshAttachment(GameSpace.ToGodot(x / 256f, y, z), -heading / 256f * Mathf.Tau, table[i * 8 + 7], heading);
        }

        var cannons = header.CannonRenderPositions.ToArray();
        var cannonPositions = new Vector3?[4];
        for (var i = 0; i < 4 && (i + 1) * 12 <= cannons.Length; i++)
        {
            float x = BitConverter.ToSingle(cannons, i * 12), y = BitConverter.ToSingle(cannons, i * 12 + 4), z = BitConverter.ToSingle(cannons, i * 12 + 8);
            if (attachments[FirstCannon + i] != null)
                cannonPositions[i] = GameSpace.ToGodot(x, y, z);
        }

        return new MeshInfo
        {
            Attachments = attachments, CannonPositions = cannonPositions, Lights = MeshLights.Read(header), Footprint = MeshFootprint.From(header),
            AnimationLengths = [header.AnimationLengths.A, header.AnimationLengths.B, header.AnimationLengths.C, header.AnimationLengths.D],
        };
    }
}
