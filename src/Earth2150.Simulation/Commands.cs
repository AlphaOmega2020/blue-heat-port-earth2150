namespace Earth2150.Simulation;

/// <summary>A player's order. Commands are the only input to the simulation, so they double as the replay/network format.</summary>
public abstract record Command(int Player);

/// <summary>
/// Moves units to a cell on <paramref name="TargetLayer"/> (0 surface, 1 underground; paths cross layers through tunnel
/// entrances). <paramref name="Queue"/>: carried out now, after the units' other orders, or only recorded (see
/// <see cref="OrderQueue"/>).
/// </summary>
public sealed record MoveCommand(int Player, IReadOnlyList<int> UnitIds, int TargetX, int TargetY, int TargetLayer = 0, OrderQueue Queue = OrderQueue.Now) : Command(Player);

public sealed record StopCommand(int Player, IReadOnlyList<int> UnitIds) : Command(Player);

/// <summary>
/// "Landen" ("Sofort hier landen!"): combat aircraft and supply transporters stop and land on the cell under them; units that
/// cannot land ignore it (SimWorld.Landing).
/// </summary>
public sealed record LandCommand(int Player, IReadOnlyList<int> UnitIds) : Command(Player);

public sealed record AttackCommand(int Player, IReadOnlyList<int> UnitIds, int TargetUnitId, OrderQueue Queue = OrderQueue.Now) : Command(Player);

/// <summary>Resumes automatic resource gathering for harvesters / container transporters.</summary>
public sealed record HarvestCommand(int Player, IReadOnlyList<int> UnitIds, OrderQueue Queue = OrderQueue.Now) : Command(Player);

/// <summary>
/// A supply centre's "Reaktion auf Munitionsanfrage" (building command 0xFC): how long a request the engine made waits before a
/// transporter is called (SimWorld.SupplyQueue).
/// </summary>
public sealed record SetSupplyReactionCommand(int Player, int StructureId, Units.SupplyReaction Reaction) : Command(Player);

/// <summary>Container transporters fetch their containers from this mine from now on (units\Carrier.eco SetContainerSource; SimWorld.Routes).</summary>
public sealed record SetContainerSourceCommand(int Player, IReadOnlyList<int> UnitIds, int BuildingId) : Command(Player);

/// <summary>
/// Transporters and harvesters unload at this refinery or transport base from now on (SetContainerDestination; SimWorld.Routes).
/// </summary>
public sealed record SetContainerDestinationCommand(int Player, IReadOnlyList<int> UnitIds, int BuildingId) : Command(Player);

/// <summary>Digging harvesters work from this cell (units\Harvester.eco SetHarvestPoint; SimWorld.Routes).</summary>
public sealed record SetHarvestPointCommand(int Player, IReadOnlyList<int> UnitIds, int X, int Y, int Layer = 0) : Command(Player);

/// <summary>
/// Queues a research topic for the player. Without <paramref name="Chain"/> its prerequisites must be researched or
/// queued; with it, every missing prerequisite is queued first, as the original's research window does (SimWorld.Research).
/// </summary>
public sealed record ResearchCommand(int Player, int ResearchId, bool Chain = false) : Command(Player);

/// <summary>
/// Cancels a queued research topic and every queued topic that needs it, refunding what was paid; without
/// <paramref name="ResearchId"/> the last queued topic.
/// </summary>
public sealed record CancelResearchCommand(int Player, int? ResearchId = null) : Command(Player);

/// <summary>Holds a queued research topic (keeping its progress) or lets it go on (the original's "Status: Pause").</summary>
public sealed record PauseResearchCommand(int Player, int ResearchId, bool Paused) : Command(Player);

/// <summary>Adds a unit blueprint to a factory's queue.</summary>
public sealed record ProduceCommand(int Player, int FactoryId, string Blueprint) : Command(Player);

/// <summary>
/// Removes a queued item: the one at <paramref name="Index"/>, or the last one when null. Refunds it if it was the
/// paid item in production.
/// </summary>
public sealed record CancelProductionCommand(int Player, int FactoryId, int? Index = null) : Command(Player);

/// <summary>Moves to a cell but engages enemies met on the way, then continues to the destination.</summary>
public sealed record AttackMoveCommand(int Player, IReadOnlyList<int> UnitIds, int TargetX, int TargetY, int TargetLayer = 0, OrderQueue Queue = OrderQueue.Now) : Command(Player);

/// <summary>
/// A building's destination (the original's building command 0xFB with cell and layer, Earth2150.exe 0x424100): where a
/// factory's new units drive, where a supply centre's transporters wait, where units that came out of a teleporter or a tunnel
/// entrance drive on (SimWorld.Teleport, SimWorld.Underground). <paramref name="Layer"/>: null keeps the building's own layer
/// (commands of older replays).
/// </summary>
public sealed record SetRallyPointCommand(int Player, int FactoryId, int X, int Y, int? Layer = null) : Command(Player);

/// <summary>
/// Places a building at the anchor cell (<paramref name="X"/>, <paramref name="Y"/>). The cells it takes follow from its
/// shape, anchor and heading (<see cref="SimWorld.FootprintOf"/>, rounded to a quarter turn like the original's), so
/// every peer agrees on them without the command carrying them. Builders work on it; with no builders it assembles itself.
/// </summary>
public sealed record BuildCommand(int Player, IReadOnlyList<int> BuilderIds, string Blueprint, int X, int Y, int Heading,
    OrderQueue Queue = OrderQueue.Now) : Command(Player);

/// <summary>
/// Takes the newest waiting LC building of <paramref name="Blueprint"/>'s type out of the player's delivery queue, refunding
/// it if it was paid; a building on its way down cannot be cancelled (SimWorld.LcDelivery).
/// </summary>
public sealed record CancelDeliveryCommand(int Player, string Blueprint) : Command(Player);

/// <summary>Sells one of the player's buildings: it is removed and half its price (scaled by health) refunded.</summary>
public sealed record SellCommand(int Player, int StructureId) : Command(Player);

/// <summary>
/// Sends builders to an existing construction site of the player (resume or help). Ignored for a building that builds itself
/// (<see cref="SimWorld.TakesHelp"/>).
/// </summary>
public sealed record AssistBuildCommand(int Player, IReadOnlyList<int> BuilderIds, int SiteId, OrderQueue Queue = OrderQueue.Now) : Command(Player);

/// <summary>
/// Lays a straight line of wall segments from one cell to another (snapped to the nearest of 8 directions). ED/UCS
/// builders put up their own wall type (Builder.WallId) segment by segment, in line order, paid in full when placed;
/// blocked cells are skipped. LC laser fences (<paramref name="Blueprint"/> LCLASERWALL) go into the delivery queue post
/// by post along the original's line, the posts linking up with beams as they come down (SimWorld.LcDelivery).
/// <paramref name="Blueprint"/> null = the builders' wall. With <paramref name="Queue"/> the builders finish their
/// current works orders first (Shift).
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
public sealed record RepairCommand(int Player, IReadOnlyList<int> UnitIds, int TargetUnitId, OrderQueue Queue = OrderQueue.Now) : Command(Player);

/// <summary>Switches automatic repair of nearby damaged units and buildings on or off (original "*AutoReparatur" / "*Reparatur aus").</summary>
public sealed record SetAutoRepairCommand(int Player, IReadOnlyList<int> UnitIds, bool On) : Command(Player);

/// <summary>
/// Repair units drive to a disabled enemy unit or building and take it over (original Convert, "Übernahme"); see
/// SimWorld.Refit.
/// </summary>
public sealed record CaptureCommand(int Player, IReadOnlyList<int> UnitIds, int TargetUnitId) : Command(Player);

/// <summary>Switches automatic take-over of disabled enemies nearby on or off (original "*CaptureModus" / "*Capture aus").</summary>
public sealed record SetAutoCaptureCommand(int Player, IReadOnlyList<int> UnitIds, bool On) : Command(Player);

/// <summary>
/// Repair units with the upgrade capability (UPG1) drive to an own unit or building and refit it with the best parts
/// researched (original Upgrade); see SimWorld.Refit.
/// </summary>
public sealed record UpgradeUnitCommand(int Player, IReadOnlyList<int> UnitIds, int TargetUnitId) : Command(Player);

/// <summary>Which parts the repair units' upgrades change (original SetUpgradeWeapons / SetUpgradeChasis / SetUpgradeShield).</summary>
public sealed record SetUpgradePartsCommand(int Player, IReadOnlyList<int> UnitIds, Units.UpgradeParts Parts) : Command(Player);

/// <summary>Repair units drive to an own or allied unit and give it their repaint colour (original Repaint); see SimWorld.Refit.</summary>
public sealed record RepaintCommand(int Player, IReadOnlyList<int> UnitIds, int TargetUnitId) : Command(Player);

/// <summary>The side colour (a player slot) the repair units repaint in (original SetRepaintSideColor, "Rasse best.").</summary>
public sealed record SetRepaintColorCommand(int Player, IReadOnlyList<int> UnitIds, int Color) : Command(Player);

/// <summary>
/// Changes the weapon on hard point <paramref name="Slot"/> of a finished own building (original ChangeWeapon,
/// "Waffenwechsel"): <paramref name="Parts"/> is the new mount ("WEAPON" or "WEAPON@SUB"; empty removes it). It costs the
/// new parts' price (half for a better part of the same line) and takes their build time under an upgrade copula; see
/// SimWorld.Refit.
/// </summary>
public sealed record ChangeWeaponCommand(int Player, int StructureId, int Slot, string Parts) : Command(Player);

/// <summary>
/// Refits every weapon of a finished own building with the best of its line researched, for half the new weapon's price
/// each (original UpgradeAllWeapons, "Waffenupgrade"); see SimWorld.Refit.
/// </summary>
public sealed record UpgradeAllWeaponsCommand(int Player, int StructureId) : Command(Player);

/// <summary>
/// Fits a shield generator to a finished own building (original building command 0x11C from the "Zentrum für
/// Gebäude-Upgrades"): <paramref name="Level"/> 0 small, 1 medium, 2 big of the building's line up to its
/// MaxShieldUpgrade, researched; -1 removes it. It costs the price difference to the fitted one and is charged full at
/// once; see SimWorld.Refit.
/// </summary>
public sealed record SetBuildingShieldCommand(int Player, int StructureId, int Level) : Command(Player);

/// <summary>Switches a building's power on or off (original "*Strom an" / "*Strom aus"); see SimWorld.Power.</summary>
public sealed record SetPowerCommand(int Player, int StructureId, bool On) : Command(Player);

/// <summary>
/// A headquarters' automation (original commands 0x10F and 0x110: "Forschung", "Konstruktion", "Autoupgrade",
/// "Verteidigung", "Stop"): one mode per headquarters, each mode on one headquarters of the player at a time;
/// <see cref="Units.HeadquartersMode.None"/> stops it. See SimWorld.Power.
/// </summary>
public sealed record HeadquartersCommand(int Player, int StructureId, Units.HeadquartersMode Mode) : Command(Player);

/// <summary>
/// Supply order on a target: supply transporters bring ammunition to it (a unit or tower), or make it their supply
/// centre and load up there (original SetTransporterSupplyCenter); other units drive to a target supply centre and
/// reload there.
/// </summary>
public sealed record SupplyCommand(int Player, IReadOnlyList<int> UnitIds, int TargetUnitId, OrderQueue Queue = OrderQueue.Now) : Command(Player);

/// <summary>Units ask for ammunition (original SendSupplyRequest, "Munition anfordern"): supply transporters serve them first.</summary>
public sealed record RequestSupplyCommand(int Player, IReadOnlyList<int> UnitIds) : Command(Player);

/// <summary>
/// "Nachladen" (original FlyForSupply / MoveToSupplyCenterForLoading): supply transporters fly back to their supply
/// centre and load up; other units with ammunition weapons go to the nearest supply centre to reload.
/// </summary>
public sealed record FetchSupplyCommand(int Player, IReadOnlyList<int> UnitIds, OrderQueue Queue = OrderQueue.Now) : Command(Player);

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
/// Adds an add-on to a finished master building (original AddSolarBattery "Solarzelle", AddGenerator "Atomreaktor",
/// AddSilos, AddPlasmaCannon): the master's add-on type (UnitStats.Structure.AddOn) placed at the anchor cell with
/// the cells its shape, anchor and heading give (like <see cref="BuildCommand"/>). It must touch the master or one of its
/// add-ons, and the master must have room (MaxAddOns). Paid when placed; the add-on assembles itself. See SimWorld.AddOns.
/// LC's solar cells go into the delivery queue under their master instead, only its room checked (SimWorld.LcDelivery).
/// </summary>
public sealed record AddOnCommand(int Player, int MasterId, int X, int Y, int Heading) : Command(Player);

/// <summary>
/// Starts (<paramref name="On"/>) or stops the self-destruction countdown of a building (original Autodestruction:
/// 10 seconds, then the building is destroyed). An unfinished construction site is cancelled that way and its unused
/// credits come back. See SimWorld.AddOns.
/// </summary>
public sealed record SelfDestructCommand(int Player, int StructureId, bool On) : Command(Player);

/// <summary>Switches a factory's production loop on or off (original ProductionContinuous "Wiederholen").</summary>
public sealed record SetProductionLoopCommand(int Player, int FactoryId, bool On) : Command(Player);

/// <summary>
/// The game's clock for every player (SimWorld.Rules): the length of a day in world ticks (<see cref="SimWorld.SetDayLength"/>,
/// 0 stops the clock), and with <paramref name="TimeOfDay"/> ≥ 0 the time of day in ticks of the original's day after
/// midnight (<see cref="SimWorld.SetTimeOfDay"/>). A single player's options ("Tageslänge", "Tag-und-Nacht-Wechsel") send it
/// at the start and whenever they change (World.DayClockSync). A network game fixes the host's length of day at the start
/// (the setup's <c>daylength=</c>) and refuses the command (<see cref="SimWorld.DayClockLocked"/>).
/// </summary>
public sealed record SetDayClockCommand(int Player, int DayLengthTicks, int TimeOfDay = -1) : Command(Player);

/// <summary>
/// Fires a super weapon at a cell (original building command 0xF8, "Angreifen" on the missile or plasma control centre
/// or one of its silos or cannons): a control centre hands the shot to its first add-on and moves that one to the back;
/// the add-on fires as soon as it is ready. See SimWorld.SuperWeapons.
/// </summary>
public sealed record SuperWeaponFireCommand(int Player, int BuildingId, int X, int Y) : Command(Player);

/// <summary>What a weather control centre makes (original commands 0x106-0x10B).</summary>
public enum WeatherOrder
{
    Rain,
    Snow,
    RainStorm,
    MeteorRain,
    Wind,
    ClearSky,
}

/// <summary>
/// A weather control centre's order at a cell ("Regen", "Schnee", "Wind" at half charge; "Gewitter", "Meteoriten",
/// "Klarer Himmel" fully charged). See SimWorld.Weather.
/// </summary>
public sealed record WeatherControlCommand(int Player, int BuildingId, WeatherOrder Order, int X, int Y) : Command(Player);

// ---------------------------------------------------------------- combat unit scripts (SimWorld.Behaviour)

/// <summary>
/// How an order joins the units' order lists (the original's order recording; see SimWorld.Behaviour): <see cref="Now"/>
/// replaces what they do and clears their list; <see cref="Append"/> (Shift) goes to the back of the list and starts at
/// once when they have nothing to do; <see cref="Record"/> goes to the back of the recording ("Befehle aufzeichnen"),
/// which <see cref="ExecuteOrdersCommand"/> plays back.
/// </summary>
public enum OrderQueue
{
    Now,
    Append,
    Record,
}

/// <summary>
/// "Feste Position" (original HoldPosition, key H): the units stop and switch to hold position (they no longer move
/// for enemies, see Units.MovementMode).
/// </summary>
public sealed record HoldPositionCommand(int Player, IReadOnlyList<int> UnitIds, OrderQueue Queue = OrderQueue.Now) : Command(Player);

/// <summary>"Patrouille zwischen zwei Punkten" (original Patrol): back and forth between where each unit stands and the target cell.</summary>
public sealed record PatrolCommand(int Player, IReadOnlyList<int> UnitIds, int TargetX, int TargetY, int TargetLayer = 0, OrderQueue Queue = OrderQueue.Now)
    : Command(Player);

/// <summary>"Einheit eskortieren" (original Escort): the units keep next to the target unit and fight what they meet.</summary>
public sealed record EscortCommand(int Player, IReadOnlyList<int> UnitIds, int TargetUnitId, OrderQueue Queue = OrderQueue.Now) : Command(Player);

/// <summary>
/// Fire at a ground point (original AttackOnPoint, CannonFireGround): the units close in until it is in range and fire at
/// it until told otherwise; area weapons (artillery) hit what stands there.
/// </summary>
public sealed record FireAtPointCommand(int Player, IReadOnlyList<int> UnitIds, int TargetX, int TargetY, int TargetLayer = 0, OrderQueue Queue = OrderQueue.Now)
    : Command(Player);

/// <summary>"Rückzug" ("Sofort zurück!", Profi script): withdraw from the nearest enemy in sight until none is left in sight.</summary>
public sealed record RetreatCommand(int Player, IReadOnlyList<int> UnitIds) : Command(Player);

/// <summary>
/// Changes a script setting of the units (the original's state buttons: "? Reaktion", "? Angriffsart", "? Zielsuche",
/// "? Rückzug", and "Skript ändern"); <paramref name="Value"/> is the enum value (Units.UnitScript, MovementMode,
/// FireMode, TargetChoice, RetreatMode, PlatoonLights for <see cref="Units.StanceKind.Lights"/>). Units whose script lacks the setting ignore it.
/// </summary>
public sealed record SetStanceCommand(int Player, IReadOnlyList<int> UnitIds, Units.StanceKind Kind, int Value) : Command(Player);

/// <summary>"Befehle aufzeichnen": starts a new recording of the units' orders (orders with <see cref="OrderQueue.Record"/> follow).</summary>
public sealed record RecordOrdersCommand(int Player, IReadOnlyList<int> UnitIds) : Command(Player);

/// <summary>"Aufnahme ausführen": the units carry out their recorded orders (instead of what they do now).</summary>
public sealed record ExecuteOrdersCommand(int Player, IReadOnlyList<int> UnitIds) : Command(Player);

/// <summary>"Wiederholen": the units' order lists run again and again (on) or once (off).</summary>
public sealed record SetOrderRepeatCommand(int Player, IReadOnlyList<int> UnitIds, bool On) : Command(Player);
