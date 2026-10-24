namespace Earth2150.Simulation;

/// <summary>A player's order. Commands are the only input to the simulation, so they double as the replay/network format.</summary>
public abstract record Command(int Player);

/// <summary>Moves units to a cell on <paramref name="TargetLayer"/> (0 surface, 1 underground; paths cross layers through tunnel entrances).</summary>
public sealed record MoveCommand(int Player, IReadOnlyList<int> UnitIds, int TargetX, int TargetY, int TargetLayer = 0) : Command(Player);

public sealed record StopCommand(int Player, IReadOnlyList<int> UnitIds) : Command(Player);

public sealed record AttackCommand(int Player, IReadOnlyList<int> UnitIds, int TargetUnitId) : Command(Player);

/// <summary>Resumes automatic resource gathering for harvesters / container transporters.</summary>
public sealed record HarvestCommand(int Player, IReadOnlyList<int> UnitIds) : Command(Player);

/// <summary>Queues a research topic for the player.</summary>
public sealed record ResearchCommand(int Player, int ResearchId) : Command(Player);

/// <summary>Removes the last queued research topic (refunding it if it was already paid for).</summary>
public sealed record CancelResearchCommand(int Player) : Command(Player);

/// <summary>Adds a unit blueprint to a factory's queue.</summary>
public sealed record ProduceCommand(int Player, int FactoryId, string Blueprint) : Command(Player);

/// <summary>
/// Removes a queued item: the one at <paramref name="Index"/>, or the last one when null. Refunds it if it was the
/// paid item in production.
/// </summary>
public sealed record CancelProductionCommand(int Player, int FactoryId, int? Index = null) : Command(Player);

/// <summary>Moves to a cell but engages enemies met on the way, then continues to the destination.</summary>
public sealed record AttackMoveCommand(int Player, IReadOnlyList<int> UnitIds, int TargetX, int TargetY, int TargetLayer = 0) : Command(Player);

public sealed record SetRallyPointCommand(int Player, int FactoryId, int X, int Y) : Command(Player);

/// <summary>
/// Places a building. <paramref name="Footprint"/> are the absolute cells it will occupy (computed by the client from the
/// model, part of the command so every peer agrees). Builders work on it; with no builders it assembles itself.
/// </summary>
public sealed record BuildCommand(int Player, IReadOnlyList<int> BuilderIds, string Blueprint, int X, int Y, int Heading,
    IReadOnlyList<(int X, int Y)> Footprint) : Command(Player);

/// <summary>Sells one of the player's buildings: it is removed and half its price (scaled by health) refunded.</summary>
public sealed record SellCommand(int Player, int StructureId) : Command(Player);

/// <summary>Sends builders to an existing construction site of the player (resume or help).</summary>
public sealed record AssistBuildCommand(int Player, IReadOnlyList<int> BuilderIds, int SiteId) : Command(Player);

/// <summary>
/// Lays a straight line of wall segments from one cell to another (snapped to the nearest of 8 directions). ED/UCS
/// builders put up their own wall type (Builder.WallId) segment by segment, in line order; LC raises self-assembling
/// laser-fence towers (<paramref name="Blueprint"/> LCLASERWALL) with beams between them. <paramref name="Blueprint"/>
/// null = the builders' wall. Paid in full when placed; blocked cells are skipped. With <paramref name="Queue"/> the
/// builders finish their current works orders first (Shift).
/// </summary>
public sealed record BuildWallCommand(int Player, IReadOnlyList<int> BuilderIds, (int X, int Y) From, (int X, int Y) To,
    string? Blueprint = null, bool Queue = false) : Command(Player);

/// <summary>
/// Builds a bridge from one shore cell to another along x or y (the original's narrow and wide bridges; wide adds a
/// second lane on the +x/+y side). Builders work across from <paramref name="From"/>; each finished piece makes its
/// cell passable for ground units. <paramref name="Queue"/>: after the builders' current works orders.
/// </summary>
public sealed record BuildBridgeCommand(int Player, IReadOnlyList<int> BuilderIds, (int X, int Y) From, (int X, int Y) To,
    bool Wide = true, bool Queue = false) : Command(Player);

/// <summary>
/// Digs a straight tunnel through the rock from <paramref name="From"/> towards <paramref name="To"/> (snapped to the
/// nearest of 8 directions; diagonals become stairs so units can pass). The first cell must touch an existing tunnel.
/// Builders go underground (through entrances) and dig cell by cell (Builder.TunnelBuildTime each, faster with more
/// builders); <paramref name="Wide"/> adds a second lane. Hard rock stops the work.
/// </summary>
public sealed record DigTunnelCommand(int Player, IReadOnlyList<int> BuilderIds, (int X, int Y) From, (int X, int Y) To,
    bool Wide = false) : Command(Player);

/// <summary>
/// Levels the rectangle of cells between two corner cells to one height (the mean of its corners), cell by cell
/// (Builder.FlatBuildTime each): steep ground becomes passable and buildable. Water, buildings and works are left out.
/// </summary>
public sealed record FlattenCommand(int Player, IReadOnlyList<int> BuilderIds, (int X, int Y) From, (int X, int Y) To,
    bool Queue = false) : Command(Player);

/// <summary>
/// Digs a trench along a straight line (8 directions), cell by cell (Builder.TrenchBuildTime each): the cells are
/// lowered so that their banks are too steep for ground units to cross.
/// </summary>
public sealed record DigTrenchCommand(int Player, IReadOnlyList<int> BuilderIds, (int X, int Y) From, (int X, int Y) To,
    bool Queue = false) : Command(Player);

/// <summary>
/// Repair units (RepTure) drive to an own or allied unit or building and repair it (original CommandRepair); see
/// SimWorld.Support. Free of charge (the original statistics list no repair costs).
/// </summary>
public sealed record RepairCommand(int Player, IReadOnlyList<int> UnitIds, int TargetUnitId) : Command(Player);

/// <summary>Switches automatic repair of nearby damaged units and buildings on or off (original "*AutoReparatur" / "*Reparatur aus").</summary>
public sealed record SetAutoRepairCommand(int Player, IReadOnlyList<int> UnitIds, bool On) : Command(Player);

/// <summary>
/// Supply order on a target: supply transporters bring ammunition to it (a unit or tower), or make it their supply
/// centre and load up there (original SetTransporterSupplyCenter); other units drive to a target supply centre and
/// reload there.
/// </summary>
public sealed record SupplyCommand(int Player, IReadOnlyList<int> UnitIds, int TargetUnitId) : Command(Player);

/// <summary>Units ask for ammunition (original SendSupplyRequest, "Munition anfordern"): supply transporters serve them first.</summary>
public sealed record RequestSupplyCommand(int Player, IReadOnlyList<int> UnitIds) : Command(Player);

/// <summary>
/// "Nachladen" (original FlyForSupply / MoveToSupplyCenterForLoading): supply transporters fly back to their supply
/// centre and load up; other units with ammunition weapons go to the nearest supply centre to reload.
/// </summary>
public sealed record FetchSupplyCommand(int Player, IReadOnlyList<int> UnitIds) : Command(Player);

/// <summary>
/// Forms a platoon of the given units. The first valid id is the leader (and fixes the kind: units of another kind are
/// left out); each member keeps its place relative to the leader. Units that already belong to a platoon are taken over
/// (platoons made empty by it are merged away).
/// </summary>
public sealed record CreatePlatoonCommand(int Player, IReadOnlyList<int> UnitIds) : Command(Player);

/// <summary>Adds units to a platoon (they keep their place relative to its leader).</summary>
public sealed record AddToPlatoonCommand(int Player, int PlatoonId, IReadOnlyList<int> UnitIds) : Command(Player);

/// <summary>Takes units out of the platoons they are in.</summary>
public sealed record RemoveFromPlatoonCommand(int Player, IReadOnlyList<int> UnitIds) : Command(Player);

/// <summary>Dissolves a platoon; the units go on with their orders.</summary>
public sealed record DisposePlatoonCommand(int Player, int PlatoonId) : Command(Player);

/// <summary>Lays the platoon out as a line, a square or four to a row.</summary>
public sealed record SetPlatoonFormationCommand(int Player, int PlatoonId, Units.PlatoonFormation Formation) : Command(Player);

/// <summary>Turns the layout of the platoon (original Turn: the buttons send +64 for right and -64 for left).</summary>
public sealed record RotatePlatoonCommand(int Player, int PlatoonId, int Angle) : Command(Player);

/// <summary>Switches the platoon's type: defensive (answers threats at the base) or normal.</summary>
public sealed record SetPlatoonTypeCommand(int Player, int PlatoonId, bool Defensive) : Command(Player);

public sealed record SetPlatoonMovementModeCommand(int Player, int PlatoonId, Units.PlatoonMovementMode Mode) : Command(Player);

public sealed record SetPlatoonLightsCommand(int Player, int PlatoonId, Units.PlatoonLights Lights) : Command(Player);

/// <summary>Walls count as targets for the platoon (the script's option that widens its search from mask 13 to mask 29), or not.</summary>
public sealed record SetPlatoonWallsCommand(int Player, int PlatoonId, bool On) : Command(Player);

/// <summary>
/// Fire at the ground (the original's AttackOnPoint): units with area-damage weapons (rockets, shells, bombs) close in to
/// their range of the cell and shell it, into the fog too, until stopped or given another order. Units without such a
/// weapon are left alone. Area damage hits hostile units around the point.
/// </summary>
public sealed record AttackPointCommand(int Player, IReadOnlyList<int> UnitIds, int X, int Y, int Layer = 0) : Command(Player);
