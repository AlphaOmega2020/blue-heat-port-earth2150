using EarthTool.PAR.Enums;
using EarthTool.PAR.Models;

namespace Earth2150.Formats.Par;

/// <summary>
/// The two phases of a UCS scaffold, a dome, in ticks: <paramref name="Closing"/> before the work, <paramref name="Opening"/> after it.
/// </summary>
public readonly record struct DomeTicks(int Closing, int Opening)
{
    public int Total => Closing + Opening;

    /// <summary>
    /// The frame of the dome's class C animation after <paramref name="progress"/> ticks of its site, whose work is done after
    /// <paramref name="work"/> ticks: one frame a tick up to the closing frame, that frame while the work goes on, then one frame
    /// a tick up to <paramref name="lastFrame"/> (Earth2150.exe 0x427D80, states 19, 20 and 22).
    /// </summary>
    public float FrameAt(float progress, int work, int lastFrame) =>
        Math.Clamp(progress < work ? Math.Min(progress, Closing) : Closing + progress - work, 0, Math.Max(lastFrame, 0));
}

/// <summary>What the rules say about the scaffold (<c>CopulaId</c>) a building goes up in.</summary>
public static class ParScaffold
{
    /// <summary>
    /// The building when it builds itself in the port. The original makes no difference between the sides there; the port
    /// follows it for UCS only (ED: issue #189; LC's buildings are delivered).
    /// </summary>
    private static Building? SelfBuilding(ParEntity? entity) =>
        entity is { Faction: ParFaction.UCS, Model: Building building } ? building : null;

    /// <summary>The scaffold a UCS building goes up in; null for every other entity and when the rules name none.</summary>
    public static ParEntity? Of(ParDatabase rules, ParEntity? entity) =>
        SelfBuilding(entity) is { } building && !string.IsNullOrWhiteSpace(building.CopulaId) &&
        rules.Find(building.CopulaId.Trim()) is { Model: Building } scaffold
            ? scaffold
            : null;

    /// <summary>
    /// How long the scaffold of a building that builds itself takes to close and to open again; null for a building that needs
    /// its builder (and for anything that is no building). One frame of the scaffold's class C animation an update
    /// (Earth2150.exe 0x42AD00, 0x427D80): it closes up to its own EndOfClosingCopulaAnimation (the shipped rules have 58, 64 or
    /// 75 for UCS) and opens over the frames that are left (117, 129 or 151 in all, so 59, 65 or 76). Without the scaffold's
    /// Animated flag the port has no opening; the original then runs both phases on another animation or not at all, which is
    /// not followed here (all shipped UCS scaffolds are animated).
    /// </summary>
    /// <param name="classCFrames">The length of a mesh's class C animation (the mesh header's), by the mesh's name.</param>
    public static DomeTicks? DomeTicksOf(ParDatabase rules, ParEntity? entity, Func<string, int> classCFrames)
    {
        if (SelfBuilding(entity) == null)
            return null;
        if (Of(rules, entity) is not { Model: Building scaffold } dome)
            return new DomeTicks(0, 0);
        var closing = Math.Max(scaffold.EndOfClosingCopulaAnimation, 0);
        var opening = scaffold.CopulaAnimationFlags.HasFlag(CopulaAnimationFlags.Animated)
            ? Math.Max(classCFrames(dome.Mesh ?? dome.Name) - closing, 0)
            : 0;
        return new DomeTicks(closing, opening);
    }
}
