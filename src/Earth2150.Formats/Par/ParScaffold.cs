using EarthTool.PAR.Enums;
using EarthTool.PAR.Models;

namespace Earth2150.Formats.Par;

/// <summary>What a UCS scaffold starts to sound or show in a tick of its site (<see cref="DomeTicks.CuesAt"/>).</summary>
[Flags]
public enum DomeCues
{
    None = 0,
    /// <summary>The site has gone up and the dome starts to close: its first sound.</summary>
    ClosingSound = 1,
    /// <summary>The effect at the edges of <see cref="ScaffoldEdges.First"/>.</summary>
    FirstPass = 2,
    /// <summary>The effect at the edges of <see cref="ScaffoldEdges.Second"/>.</summary>
    SecondPass = 4,
    /// <summary>The work is done and the dome starts to open: its last sound.</summary>
    OpeningSound = 8,
}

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

    /// <summary>
    /// What starts in the tick that brought the site to <paramref name="progress"/>. A site gains one a tick, so each of these comes
    /// once. In Earth2150.exe the first sound is asked for as the site goes up (0x42AD00) [port: also for a scaffold with neither
    /// Animated nor EdBuild, which the original leaves silent; only a mod has one]. The effect is asked for in the update that finds
    /// the dome on frame 5, before it steps to 6, and in the one that brings it to 5 before its closing frame (0x427D80, state 19).
    /// The last sound comes with the end of the work (0x42B470).
    /// </summary>
    /// <param name="animated">The scaffold has its Animated flag; without it there are no passes. A dome with no opening
    /// never gets to its last sound: its site is finished in that tick.</param>
    public DomeCues CuesAt(int progress, int work, bool animated)
    {
        var cues = progress == 1 ? DomeCues.ClosingSound : DomeCues.None;
        if (animated && progress == 6 && progress <= Closing)
            cues |= DomeCues.FirstPass;
        if (animated && progress == Closing - 5 && progress > 0)
            cues |= DomeCues.SecondPass;
        if (progress == work)
            cues |= DomeCues.OpeningSound;
        return cues;
    }

    /// <summary>Whether the site is at work, between the closed dome and the end of the work: its sound loops (0x427D80, 0x42B470).</summary>
    public bool WorksAt(int progress, int work) => progress >= Closing && progress < work;
}

/// <summary>
/// What a scaffold's rules let it sound and show: three wave packs of its sound entity (<c>SND_COPULA</c>), the effect at its edges
/// (<c>BuildExplosionId</c>) and the sides it closes to. Null where the rules name nothing.
/// </summary>
/// <param name="ClosingSound">NormalWavePack2, <c>BS_Copula_Open</c>: the names are the other way round from the dome's motion.</param>
/// <param name="WorkSound">LoopedWavePack2, <c>BS_Build</c>.</param>
/// <param name="OpeningSound">NormalWavePack3, <c>BS_Copula_Close</c>.</param>
public sealed record DomeShow(string? ClosingSound, string? WorkSound, string? OpeningSound, string? Effect, CopulaAnimationFlags Flags)
{
    public bool Animated => Flags.HasFlag(CopulaAnimationFlags.Animated);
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

    /// <summary>
    /// What the scaffold of a building sounds and shows; null without a scaffold (<see cref="Of"/>: ED, LC). The numbers of the
    /// packs are the sound flags the original raises: 2 as the site goes up (0x42AD00), 32 while the work goes on (0x427D80), 4 at
    /// its end (0x42B470).
    /// </summary>
    public static DomeShow? ShowOf(ParDatabase rules, ParEntity? entity)
    {
        if (Of(rules, entity) is not { Model: Building scaffold })
            return null;
        var sounds = Named(scaffold.SoundPackId) is { } id ? rules.Find(id)?.Model as SoundPack : null;
        return new DomeShow(Named(sounds?.NormalWavePack2), Named(sounds?.LoopedWavePack2), Named(sounds?.NormalWavePack3),
            Named(scaffold.BuildExplosionId), scaffold.CopulaAnimationFlags);
    }

    private static string? Named(string? name) => string.IsNullOrWhiteSpace(name) ? null : name.Trim();
}
