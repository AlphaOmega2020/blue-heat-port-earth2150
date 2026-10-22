using Godot;

namespace Earth2150.World;

/// <summary>
/// Wakes for the modern water (<see cref="WaterStyle"/>): ships and hover units moving over water report themselves
/// (<see cref="UnitMotion"/>), the terrain renderer hands the nearest few to the water shader each frame, which draws a
/// foam trail and the V of the bow waves behind each. The shader only shows them in cells currently in sight, so they
/// never give away units in the fog of war. Inactive (reports are dropped) while no modern water is drawn.
/// </summary>
public static class WaterWakes
{
    /// <summary>Wakes per frame the shader takes (its <c>wakes</c> array size).</summary>
    public const int Max = 24;

    private static readonly List<Vector4> Reported = new();
    private static readonly Vector4[] Buffer = new Vector4[Max];
    private static ulong _uploadedFrame;
    private static int _lastCount;

    /// <summary>
    /// A floating unit at <paramref name="position"/> (Godot X/Z) moving along <paramref name="yaw"/> (Godot yaw: forward is
    /// (cos, -sin) on the map) at <paramref name="speed"/> cells per second.
    /// </summary>
    public static void Report(Vector2 position, float yaw, float speed)
    {
        // Only while a modern water material took the reports of the last frames.
        if (Engine.GetProcessFrames() - _uploadedFrame > 2 || Reported.Count >= 4 * Max)
            return;
        Reported.Add(new Vector4(position.X, position.Y, Mathf.Cos(yaw) * speed, -Mathf.Sin(yaw) * speed));
    }

    /// <summary>Gives the wakes reported since the last call (nearest to <paramref name="focus"/> first) to the water.</summary>
    public static void Upload(ShaderMaterial water, Vector2 focus)
    {
        _uploadedFrame = Engine.GetProcessFrames();
        if (Reported.Count > Max)
            Reported.Sort((a, b) => new Vector2(a.X, a.Y).DistanceSquaredTo(focus).CompareTo(new Vector2(b.X, b.Y).DistanceSquaredTo(focus)));
        var count = Math.Min(Reported.Count, Max);
        Reported.CopyTo(0, Buffer, 0, count);
        Reported.Clear();
        if (count == 0 && _lastCount == 0)
            return;
        _lastCount = count;
        water.SetShaderParameter("wakes", Buffer);
        water.SetShaderParameter("wake_count", count);
    }
}
