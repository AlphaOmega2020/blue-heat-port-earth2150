namespace Earth2150.Simulation.Units;

/// <summary>Builder works an entity belongs to (see <see cref="SimWorld"/> works: walls, bridges, laser fences).</summary>
public enum WorksKind
{
    None,
    /// <summary>ED/UCS wall segment (one cell); blocks ground units once built. Passive: never auto-targeted.</summary>
    Wall,
    /// <summary>Bridge piece (one cell over water); makes its cell passable for ground units once built. Passive.</summary>
    Bridge,
    /// <summary>LC laser-fence tower (a building); linked towers span a laser beam that blocks ground units.</summary>
    LaserWall,
    /// <summary>Levelling an area of terrain to one height (the original "Land einebnen").</summary>
    Flatten,
    /// <summary>Digging a trench: a line of cells lowered so that its banks stop ground units (the original "Graben").</summary>
    Trench,
}

/// <summary>
/// The bridge piece set of a faction, from the consecutive PAR run that starts at <c>Builder.BridgeId</c>
/// (EDBRIDGE1..7, UCSBRIDGE1..7): 1 narrow end, 2 narrow span, 4 wide span, 6/7 wide end on the left/right lane.
/// </summary>
public sealed record BridgePieces(string NarrowEnd, string NarrowSpan, string WideSpan, string WideLeftEnd, string WideRightEnd);

/// <summary>What a builder vehicle can put up besides buildings (original Builder parameters).</summary>
public sealed class BuilderStats
{
    /// <summary>Wall segment blueprint (Builder.WallId: EDWALL0, UCSWALL), or null.</summary>
    public string? Wall { get; init; }
    /// <summary>Bridge pieces (Builder.BridgeId run), or null.</summary>
    public BridgePieces? Bridge { get; init; }
    /// <summary>Profile id of the tunnels the builder digs (Builder.TunnelNumber: ED 36, UCS 28), or -1.</summary>
    public int TunnelId { get; init; } = -1;
    /// <summary>Ticks of work per dug tunnel cell (Builder.TunnelBuildTime).</summary>
    public int TunnelTicks { get; init; } = 50;
    /// <summary>Ticks of work per levelled cell (Builder.FlatBuildTime).</summary>
    public int FlattenTicks { get; init; } = 50;
    /// <summary>Ticks of work per trench cell (Builder.TrenchBuildTime).</summary>
    public int TrenchTicks { get; init; } = 50;
}
