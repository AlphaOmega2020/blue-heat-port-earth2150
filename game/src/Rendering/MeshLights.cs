using Earth2150.Core;
using EarthTool.MSH.Assets;
using Godot;

namespace Earth2150.Rendering;

/// <summary>
/// One of a mesh's static lights (vehicle headlights, building floodlights and lamps), in Godot space relative to the
/// mesh root. The original switches them on at night: spots draw a visible cone plus a flare and light a pool on the
/// terrain at their target point, omnis light a pool around themselves (see third_party/EarthTool/docs/MSH_FORMAT.md,
/// "Light record area").
/// </summary>
/// <param name="Spot">Spot (directional cone) rather than omni.</param>
/// <param name="Position">Light source in mesh space.</param>
/// <param name="Color">Light colour (the records use 0..1 RGB, mostly white, pale blue, red or amber).</param>
/// <param name="Direction">Unit vector from the source towards the target (spots only; down for omnis).</param>
/// <param name="Length">Source-target distance in cells, also the visible cone length (spots only).</param>
/// <param name="ConeTangent">Tangent of the cone's half angle (spots only).</param>
/// <param name="Amplitude">Terrain-light amplitude (1 for almost every light).</param>
public readonly record struct MeshLight(bool Spot, Vector3 Position, Color Color, Vector3 Direction, float Length, float ConeTangent, float Amplitude)
{
    /// <summary>The lit point on the ground plane of the mesh (spots: source + length along the heading).</summary>
    public Vector3 Target => Spot ? Position + new Vector3(Direction.X, 0, Direction.Z).Normalized() * Length : Position;
}

/// <summary>Reads the four spot and four omni records of a static MSH header.</summary>
public static class MeshLights
{
    // Runtime attachment indices of the lights' quantized position mirrors: a light is active unless its X word is 0x8000.
    private const int FirstSpotAttachment = 12;
    private const int FirstOmniAttachment = 16;
    private const int SpotRecordSize = 0x30;
    private const int OmniRecordSize = 0x1C;

    public static MeshLight[] Read(CommonMeshBaseHeader header)
    {
        var table = header.AttachmentTable.ToArray();
        var spots = header.StaticSpotLights.ToArray();
        var omnis = header.StaticOmniLights.ToArray();
        var lights = new List<MeshLight>();
        for (var i = 0; i < 4; i++)
        {
            if (!Active(table, FirstSpotAttachment + i) || (i + 1) * SpotRecordSize > spots.Length)
                continue;
            var b = i * SpotRecordSize;
            float F(int offset) => BitConverter.ToSingle(spots, b + offset);
            // Position in model space like the attachment records (see GameSpace). The heading byte turns from +X towards
            // -Y (the model's left): the engine draws the cone along (cos, -sin) and subtracts the heading from the owner's
            // heading for the terrain pool (EarthTool MSH_FORMAT.md, "Light record area").
            var angle = spots[b + 0x1C] / 256f * Mathf.Tau;
            var horizontal = GameSpace.ToGodot(Mathf.Cos(angle), -Mathf.Sin(angle), 0);
            var slope = F(0x28);
            var light = new MeshLight(true, GameSpace.ToGodot(F(0x00), F(0x04), F(0x08)), Rgb(F(0x0C), F(0x10), F(0x14)),
                (horizontal + new Vector3(0, slope, 0)).Normalized(), F(0x18), F(0x20), F(0x2C));
            if (Finite(light))
                lights.Add(light);
        }

        for (var i = 0; i < 4; i++)
        {
            if (!Active(table, FirstOmniAttachment + i) || (i + 1) * OmniRecordSize > omnis.Length)
                continue;
            var b = i * OmniRecordSize;
            float F(int offset) => BitConverter.ToSingle(omnis, b + offset);
            var light = new MeshLight(false, GameSpace.ToGodot(F(0x00), F(0x04), F(0x08)), Rgb(F(0x0C), F(0x10), F(0x14)),
                Vector3.Down, 0f, 0f, F(0x18));
            if (Finite(light))
                lights.Add(light);
        }

        return lights.ToArray();
    }

    private static bool Active(byte[] table, int index) =>
        (index + 1) * 8 <= table.Length && BitConverter.ToInt16(table, index * 8) != short.MinValue;

    private static Color Rgb(float r, float g, float b) => new(Mathf.Clamp(r, 0f, 1f), Mathf.Clamp(g, 0f, 1f), Mathf.Clamp(b, 0f, 1f));

    private static bool Finite(MeshLight light) =>
        light.Position.IsFinite() && light.Direction.IsFinite() && float.IsFinite(light.Length) && float.IsFinite(light.ConeTangent) &&
        Mathf.Abs(light.Position.X) < 64 && Mathf.Abs(light.Position.Y) < 64 && Mathf.Abs(light.Position.Z) < 64;
}
