using EarthTool.PAR.Models;

namespace Earth2150.Formats.Par;

/// <summary>What the rules say about a builder's crane at buildings, walls and bridges (<c>AnimBuildObject*</c>).</summary>
public static class ParBuilderArm
{
    /// <summary>
    /// Ticks the crane takes to go up and down, one frame an update (Earth2150.exe 0x43BF80, 0x43C240: the distance between the
    /// first and the last frame of the start and the end range; 13 for UCSUBU1, 19 for EDUBU1). (0, 0) for anything that is no
    /// builder. At most 255: the original keeps the frame in a byte.
    /// </summary>
    public static (int Raise, int Lower) Ticks(ParEntity? entity) => entity?.Model is Builder builder
        ? (Length(builder.AnimBuildObjectStartStart, builder.AnimBuildObjectStartEnd), Length(builder.AnimBuildObjectEndStart, builder.AnimBuildObjectEndEnd))
        : (0, 0);

    private static int Length(int from, int to) => (int)Math.Min(Math.Abs((long)to - from), 255);
}
