using EarthTool.PAR.Models;

namespace Earth2150.Formats.Par;

/// <summary>What the rules say about the scaffold (<c>CopulaId</c>) a building goes up in.</summary>
public static class ParScaffold
{
    /// <summary>
    /// How long the scaffold of a building that builds itself takes to open, in ticks; null for a building that needs its
    /// builder (and for anything that is no building). The length is the scaffold's own EndOfClosingCopulaAnimation, one frame
    /// an update (Earth2150.exe 0x42AD00, 0x427D80; the shipped rules have 58, 64 or 75 for UCS). The original makes no
    /// difference between the sides there; the port follows it for UCS only (ED: issue #189; LC's buildings are delivered).
    /// The scaffold's Animated flag is not checked: all shipped UCS scaffolds are animated.
    /// </summary>
    public static int? OpeningTicks(ParDatabase rules, ParEntity? entity)
    {
        if (entity is not { Faction: ParFaction.UCS, Model: Building building })
            return null;
        return !string.IsNullOrWhiteSpace(building.CopulaId) && rules.Find(building.CopulaId.Trim())?.Model is Building scaffold
            ? Math.Max(scaffold.EndOfClosingCopulaAnimation, 0)
            : 0;
    }
}
