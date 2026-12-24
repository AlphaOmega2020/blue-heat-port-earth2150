using Earth2150.Simulation.Combat;
using Earth2150.Simulation.Economy;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;

namespace Earth2150.Simulation;

/// <summary>
/// The authoritative, deterministic game state, advanced in fixed ticks. Commands issued by players are applied at the
/// start of the next tick in issue order. Iteration is always in id order. Each tick:
/// commands â†’ movement â†’ targeting and weapons â†’ projectiles â†’ removal of destroyed units.
/// </summary>
public sealed partial class SimWorld
{
    public const int TicksPerSecond = 20;
    /// <summary>Owner id for neutral entities (never targeted automatically). Player slots are 0..15.</summary>
    public const int NeutralOwner = -1;
    /// <summary>Turret aim tolerance before a weapon fires (binary angle, about 5.6Â°).</summary>
    private const int AimTolerance = 1024;
    private const int RepathInterval = 20;

    private readonly List<Unit> _units = [];
    private readonly Dictionary<int, Unit> _byId = new();
    private readonly List<Projectile> _projectiles = [];
    /// <summary>Emptied lists of struck unit ids, for the area waves (<see cref="Projectile.Struck"/>): a wave starts in the tick without allocating.</summary>
    private readonly Stack<List<int>> _struckPool = new();
    private readonly List<Command> _pending = [];
    private readonly List<SimEvent> _events = [];
    private readonly Pathfinder _pathfinder;
    private int _nextId = 1;

    public int Tick { get; private set; }
    public NavGrid Nav { get; }
    public DeterministicRandom Random { get; }
    /// <summary>The seed the world was created with (the game seed; computer players derive theirs from it).</summary>
    public ulong Seed { get; }
    public IReadOnlyList<Unit> Units => _units;
    public IReadOnlyList<Projectile> Projectiles => _projectiles;
    /// <summary>Events produced by the most recent <see cref="Step"/>.</summary>
    public IReadOnlyList<SimEvent> Events => _events;

    public SimWorld(NavGrid nav, ulong seed, ResourceField? resources = null)
    {
        Nav = nav;
        Resources = resources ?? new ResourceField(nav.Width, nav.Height);
        Seed = seed;
        Random = new DeterministicRandom(seed);
        _pathfinder = new Pathfinder(nav);
    }

    public Unit? Find(int id) => _byId.GetValueOrDefault(id);

    /// <summary>
    /// Spawns a building occupying <paramref name="footprint"/> (absolute cells) on <paramref name="layer"/>; its position
    /// is the anchor cell centre.
    /// </summary>
    public Unit SpawnStructure(string typeId, int owner, (int X, int Y) anchor, int heading, UnitStats stats, IReadOnlyList<(int X, int Y)> footprint,
        int layer = SurfaceLayer)
    {
        var unit = SpawnUnit(typeId, owner, FixVec2.CellCenter(anchor.X, anchor.Y), heading, stats, layer);
        unit.Footprint = footprint.ToList();
        foreach (var (x, y) in unit.Footprint)
            NavFor(layer).Occupy(x, y, true);
        SetOpenCorners(unit);
        ReplanThrough(unit.Footprint, layer); // units whose way it now blocks plan around it
        return unit;
    }

    /// <summary>Spawns a building on the cells its shape gives at <paramref name="anchor"/> and <paramref name="heading"/> (<see cref="FootprintOf"/>).</summary>
    public Unit SpawnStructure(string typeId, int owner, (int X, int Y) anchor, int heading, UnitStats stats, int layer = SurfaceLayer) =>
        SpawnStructure(typeId, owner, anchor, heading, stats, FootprintOf(stats, anchor, heading), layer);

    /// <summary>
    /// The cells a building takes standing at <paramref name="anchor"/> with <paramref name="heading"/> (binary angle, rounded
    /// to a quarter turn): the offsets of its <see cref="StructureStats.Footprint"/> for that turn, or the anchor cell alone
    /// where it has no shape. Every peer computes the same cells from the same rules.
    /// </summary>
    public static List<(int X, int Y)> FootprintOf(UnitStats stats, (int X, int Y) anchor, int heading)
    {
        var offsets = (stats.Structure?.Footprint ?? FootprintShape.Single).Offsets(FootprintShape.Bucket(heading));
        var cells = new List<(int X, int Y)>(offsets.Count);
        foreach (var (dx, dy) in offsets)
            cells.Add((anchor.X + dx, anchor.Y + dy));
        return cells;
    }

    /// <summary>
    /// Marks the corners of a building's cells past which a diagonal step stays open (the original's mesh corner maps, Earth2150.exe
    /// 0x547570): units cut those corners, every other corner of a building is closed to them. Cells of the footprint the shape does not
    /// know (explicit footprints) keep all corners closed. With <paramref name="within"/> only the cells among these are marked.
    /// </summary>
    internal void SetOpenCorners(Unit unit, IReadOnlyList<(int X, int Y)>? within = null) =>
        StampOpenCorners(NavFor(unit.Layer), unit.Stats, unit.Heading, unit.Position.Cell, unit.Footprint, within);

    /// <summary>
    /// <see cref="SetOpenCorners"/> for a building given by its parts, on any grid of its layer: the one rule of the map and of what a
    /// player knows of it (<see cref="SiteKnowledge"/>).
    /// </summary>
    internal static void StampOpenCorners(NavGrid nav, UnitStats stats, int heading, (int X, int Y) anchor, IReadOnlyList<(int X, int Y)> footprint,
        IReadOnlyList<(int X, int Y)>? within = null)
    {
        var quarter = FootprintShape.Bucket(heading);
        if (stats.Structure?.Footprint is not { } shape || shape.Corners(quarter) is not { } corners)
            return;
        var offsets = shape.Offsets(quarter); // the cells of FootprintOf, without its list
        for (var i = 0; i < offsets.Count; i++)
        {
            var cell = (X: anchor.X + offsets[i].X, Y: anchor.Y + offsets[i].Y);
            if (corners[i] != 0 && Covers(footprint, cell) && (within == null || Covers(within, cell)))
                nav.SetOpenCorners(cell.X, cell.Y, corners[i]);
        }
    }

    /// <summary>
    /// Takes the corners a building's mesh keeps open off its cells (before they are freed: <see cref="NavGrid.Occupy"/>). Returns whether
    /// something else still blocks one of those cells, so that other buildings on it mark theirs again (<see cref="ReleaseFootprint"/>).
    /// </summary>
    internal static bool ClearOpenCorners(NavGrid nav, UnitStats stats, int heading, (int X, int Y) anchor, IReadOnlyList<(int X, int Y)> footprint)
    {
        var quarter = FootprintShape.Bucket(heading);
        if (stats.Structure?.Footprint is not { } shape || shape.Corners(quarter) is not { } corners)
            return false;
        var shared = false;
        var offsets = shape.Offsets(quarter); // the cells of FootprintOf, without its list
        for (var i = 0; i < offsets.Count; i++)
        {
            var cell = (X: anchor.X + offsets[i].X, Y: anchor.Y + offsets[i].Y);
            if (corners[i] != 0 && Covers(footprint, cell) && nav.OpenCorners(cell.X, cell.Y) != 0)
            {
                nav.SetOpenCorners(cell.X, cell.Y, 0);
                shared |= nav.OccupancyCount(cell.X, cell.Y) > 1;
            }
        }

        return shared;
    }

    /// <summary>
    /// Frees the cells of a building's footprint (destroyed, sold, removed by a script, a tunnel entrance once linked) and takes the
    /// corners its mesh kept open there with it, whatever else still blocks those cells (a laser beam, a wall). The original keeps
    /// no count of what blocks a cell: a building that goes away has the rectangle around it baked again from the terrain alone
    /// (0x420860 → 0x561180 → 0x6ABD00 → 0x6AEC60), then every building, wall, fence and bridge left there stamps itself again
    /// (0x54B730 calls each object's stamp: 0x41A220 → `Footprint_Stamp` 0x547570, and a fence post's beam 0x42CBA0, which closes
    /// edges and opens no corner). So only the corners of what is left stay open: another building of the world on the same cells marks
    /// its own again here, on these cells only and in the units' order, as a loaded world marks them. The units are gone through only
    /// when something else still blocks a cell whose corners went.
    /// </summary>
    internal void ReleaseFootprint(Unit unit)
    {
        var nav = NavFor(unit.Layer);
        var shared = ClearOpenCorners(nav, unit.Stats, unit.Heading, unit.Position.Cell, unit.Footprint);
        for (var i = 0; i < unit.Footprint.Count; i++)
            nav.Occupy(unit.Footprint[i].X, unit.Footprint[i].Y, false);
        if (!shared)
            return;
        for (var u = 0; u < _units.Count; u++)
        {
            var other = _units[u];
            if (other == unit || !other.IsAlive || other.Layer != unit.Layer)
                continue;
            for (var i = 0; i < other.Footprint.Count; i++)
            {
                if (Covers(unit.Footprint, other.Footprint[i]))
                {
                    SetOpenCorners(other, unit.Footprint);
                    break;
                }
            }
        }
    }

    /// <summary>Spawns a unit on <paramref name="layer"/> (0 surface, 1 underground).</summary>
    public Unit SpawnUnit(string typeId, int owner, FixVec2 position, int heading = 0, UnitStats? stats = null, int layer = SurfaceLayer)
    {
        var unit = new Unit { Id = _nextId++, TypeId = typeId, Owner = owner, Stats = stats ?? new UnitStats { MaxHp = 100 } };
        unit.Position = position;
        unit.Layer = layer;
        unit.Heading = heading & 0xFFFF;
        unit.Hp = unit.Stats.MaxHp;
        unit.Weapons = unit.Stats.Weapons.Select(w => new WeaponState(w)).ToList();
        // Supply transporters carry nothing of their own: they load at their centre for its requests (SimWorld.SupplyQueue).
        unit.Mines = unit.Stats.Sapper?.MaxMines ?? 0; // minelayers leave the factory full (the original's constructor, 0x532084)
        unit.Temperature = BaseHeat(unit.Stats.CalorificCapacity, AmbientTemperature); // as warm as the air (0x40C27A)
        unit.UntouchedHeat = unit.Temperature; // the presentation's heat without lasers (Unit.UntouchedHeat)
        if (unit.IsAircraft)
            SetAirHeight(unit);
        _units.Add(unit);
        _byId[unit.Id] = unit;
        return unit;
    }

    /// <summary>
    /// Sees every issued command before it is queued; returning false drops it. Replays use it to record the human
    /// players' commands and to block live input while a recording plays (see Replay/CommandLog).
    /// </summary>
    public Func<Command, bool>? CommandGate { get; set; }

    public void Issue(Command command)
    {
        if (CommandGate?.Invoke(command) == false)
            return;
        _pending.Add(command);
    }

    /// <summary>
    /// DEBUG ONLY: per-phase timing of <see cref="Step"/> (benchmarks, --load-profile); null by default. Profiling only
    /// reads the clock between phases, so a profiled step is the same step.
    /// </summary>
    public Diagnostics.SimProfiler? Profiler { get; set; }

    public void Step()
    {
        var profiler = Profiler;
        var t = profiler != null ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
        _events.Clear();
        _weaponsPhaseDone = false;
        FlushDeferredEvents(); // scripts' decisions between steps (SimWorld.Artefacts, SimWorld.GameRules)
        RebuildUnitCells(); // who holds which cell, for the commands' site checks and the doors (SimWorld.Cells)
        StampStructureCells(); // the line of fire reads it in the behaviour and movement phases too (SimWorld.Projectiles)
        foreach (var command in _pending)
            Apply(command);
        _pending.Clear();
        t = Mark(profiler, Diagnostics.SimProfiler.Phase.Commands, t);

        UpdateVision();
        t = Mark(profiler, Diagnostics.SimProfiler.Phase.Vision, t);
        BuildSpatialIndex(); // positions are fixed until movement (see SimWorld.Spatial)
        if (_platoonOrder.Count > 0)
            UpdatePlatoonEngagement(); // platoons pick targets as groups (SimWorld.PlatoonCombat); their members are skipped below
        foreach (var unit in _units)
            UpdateBehaviour(unit); // unit scripts: order lists, idle fights, patrols, escorts, retreats (SimWorld.Behaviour)
        _spatialValid = false;
        t = Mark(profiler, Diagnostics.SimProfiler.Phase.AutoEngage, t);
        if (_platoonOrder.Count > 0)
            UpdatePlatoons(); // chunks of path for marching platoons, members stepping to their places (SimWorld.PlatoonMovement)
        t = Mark(profiler, Diagnostics.SimProfiler.Phase.Platoons, t);
        RebuildUnitCells(); // one unit per cell: who holds which (SimWorld.Cells)
        foreach (var unit in _units)
            UpdateMovement(unit);
        t = Mark(profiler, Diagnostics.SimProfiler.Phase.Movement, t);
        UpdateTeleporters(); // vehicles on a connected teleporter's pad come out at the other end (SimWorld.Teleport)
        t = Mark(profiler, Diagnostics.SimProfiler.Phase.Collisions, t);
        BuildSpatialIndex(); // positions are fixed through weapons and projectiles
        StampStructureCells(); // which building stands where, for the line of fire and shots in flight (SimWorld.Projectiles)
        foreach (var unit in _units)
            UpdateWeapons(unit);
        _weaponsPhaseDone = true;
        t = Mark(profiler, Diagnostics.SimProfiler.Phase.Weapons, t);
        UpdateMissileDefence(); // SDI and anti-rocket weapons shoot missiles down (SimWorld.SuperWeapons)
        UpdateProjectiles();
        UpdateSuperWeapons(); // silos, plasma cannons, weather control, super missiles, the weather (SimWorld.SuperWeapons, SimWorld.Weather)
        _spatialValid = false;
        t = Mark(profiler, Diagnostics.SimProfiler.Phase.Projectiles, t);
        UpdateCombatStatus();
        UpdateSupport(); // timed with the combat status
        UpdateRefits(); // buildings' weapon changes under upgrade copulas (SimWorld.Refit)
        UpdateBanners(); // banners' experience levels for the entities nearby (SimWorld.Experience)
        UpdateStealth(); // radars, screamers and shadow generators mark the entities nearby (SimWorld.Stealth)
        UpdateMines(); // minelayers at work, mines going off, minelayers uncovering mines (SimWorld.Mines)
        t = Mark(profiler, Diagnostics.SimProfiler.Phase.CombatStatus, t);
        UpdateEconomy();
        t = Mark(profiler, Diagnostics.SimProfiler.Phase.Economy, t);
        UpdateConstruction();
        t = Mark(profiler, Diagnostics.SimProfiler.Phase.Construction, t);
        UpdateUnderground();
        t = Mark(profiler, Diagnostics.SimProfiler.Phase.Underground, t);
        UpdateWorks();
        t = Mark(profiler, Diagnostics.SimProfiler.Phase.Works, t);
        UpdateProduction();
        UpdateDeliveryQueues(); // LC buildings ordered, paid and sent off (SimWorld.LcDelivery)
        UpdateDeliveryFlights(); // and lowered by their transporters; a building shot down this tick falls
        t = Mark(profiler, Diagnostics.SimProfiler.Phase.Production, t);
        UpdateResearch();
        t = Mark(profiler, Diagnostics.SimProfiler.Phase.Research, t);
        UpdateTransport(); // boarding at landing zones, space port launches (SimWorld.Transport)
        UpdateArtefacts(); // pickups and respawns (SimWorld.Artefacts)
        CountStatistics(); // end-of-game statistics, before the destroyed are removed (SimWorld.Statistics)
        RemoveDestroyed();
        t = Mark(profiler, Diagnostics.SimProfiler.Phase.Removal, t);
        UpdateVictory();
        Mark(profiler, Diagnostics.SimProfiler.Phase.Victory, t);

        _weaponsPhaseDone = false; // between two steps everything that happens comes before the next step's weapons
        Tick++;
    }

    /// <summary>Adds the time since <paramref name="start"/> to a phase when profiling (see <see cref="Profiler"/>).</summary>
    private static long Mark(Diagnostics.SimProfiler? profiler, Diagnostics.SimProfiler.Phase phase, long start) =>
        profiler?.Mark(phase, start) ?? 0;

    // ---------------------------------------------------------------- commands

    private void Apply(Command command)
    {
        // A unit order: aircraft being rearmed over a pad refuse it (SimWorld.Rearm); OwnedUnits leaves them out meanwhile.
        var outer = _orderInApply; // an Apply from inside an Apply (an order list's next order) gives the outer order back
        _orderInApply = UnitOrderOf(command).Ids != null ? command : null;
        try
        {
            ApplyCore(command);
        }
        finally
        {
            _orderInApply = outer;
        }
    }

    /// <summary>The unit order being applied, which aircraft rearming over a pad refuse (null: none; SimWorld.Rearm).</summary>
    private Command? _orderInApply;

    /// <summary>
    /// Whether this step's weapons phase has run: tells a held beam's cut mark apart (<see cref="WeaponPace.BeamCutEarly"/> before
    /// the weapons, <see cref="WeaponPace.BeamCutLate"/> after them; <see cref="BeamCutMark"/>). Transient: not saved and not hashed.
    /// It is false at the start and the end of every step, so a snapshot captured between ticks needs no value of it, and a world
    /// restored from one steps exactly as the live one would.
    /// </summary>
    private bool _weaponsPhaseDone;

    private void ApplyCore(Command command)
    {
        // Help on a building that builds itself is no order at all: the builders keep what they are doing and their lists.
        if (command is AssistBuildCommand help && Find(help.SiteId) is { } helped && BuildsAlone(helped))
            return;
        if (PrepareUnitOrder(command))
            return; // into the units' order lists (SimWorld.Behaviour)
        CancelTravel(command);
        NotePlatoonOrder(command);
        switch (command)
        {
            case MoveCommand move:
            {
                var units = OwnedUnits(move.Player, move.UnitIds);
                DropOrderedPlatoonMembers(units); // a platoon ordered as a whole moves in formation
                var goals = FormationCells(move.TargetX, move.TargetY, units, move.TargetLayer);
                for (var i = 0; i < units.Count; i++)
                {
                    units[i].AttackOrderTargetId = 0;
                    units[i].AutoHarvest = false;
                    units[i].Harvest = HarvestState.Idle;
                    units[i].AttackMoving = false;
                    units[i].Order = UnitOrder.Move;
                    PlanPath(units[i], goals[i], move.TargetLayer);
                }

                StartPlatoonMoves(move.TargetX, move.TargetY, move.TargetLayer, attackMove: false);
                break;
            }

            case AttackMoveCommand attackMove:
            {
                var units = OwnedUnits(attackMove.Player, attackMove.UnitIds);
                DropOrderedPlatoonMembers(units);
                var goals = FormationCells(attackMove.TargetX, attackMove.TargetY, units, attackMove.TargetLayer);
                for (var i = 0; i < units.Count; i++)
                {
                    // Already attack-moving and in a fight with an enemy met on the way: the fight goes on and the unit
                    // heads for the new goal afterwards (see EndAttack). Renewing the order (computer players do every
                    // second) used to break off the fight, turn the unit towards the goal and bring it back when the
                    // enemy was out of range, again and again.
                    var fighting = units[i] is { AttackMoving: true, Order: UnitOrder.Attack } && Find(units[i].AttackOrderTargetId) is { IsAlive: true };
                    if (RefusesAttack(units[i], null))
                        continue; // a computer player's unit fleeing with empty ammunition weapons (SimWorld.Behaviour)
                    units[i].AutoHarvest = false;
                    units[i].Harvest = HarvestState.Idle;
                    units[i].AttackMoving = true;
                    units[i].AttackMoveGoal = goals[i];
                    units[i].AttackMoveLayer = attackMove.TargetLayer;
                    if (fighting)
                        continue;
                    units[i].AttackOrderTargetId = 0;
                    units[i].Order = UnitOrder.Move;
                    PlanPath(units[i], goals[i], attackMove.TargetLayer);
                }

                StartPlatoonMoves(attackMove.TargetX, attackMove.TargetY, attackMove.TargetLayer, attackMove: true);
                break;
            }

            case AttackCommand attack when Find(attack.TargetUnitId) is { IsAlive: true } target:
                foreach (var unit in OwnedUnits(attack.Player, attack.UnitIds))
                    OrderAttack(unit, target);
                break;

            case StopCommand stop:
                foreach (var unit in OwnedUnits(stop.Player, stop.UnitIds))
                {
                    unit.Order = UnitOrder.Idle;
                    unit.AttackOrderTargetId = 0;
                    unit.AttackMoving = false;
                    unit.AutoHarvest = false;
                    unit.Harvest = HarvestState.Idle;
                    unit.Path.Clear();
                    TryBreakOffTurn(unit); // a start the unit has not begun to drive is given up: it stops where it stands (SimWorld.Cells)
                }

                BeginFormingOrdered(); // a platoon stopped as a whole steps into shape around its leader
                break;

            case SetContainerSourceCommand or SetContainerDestinationCommand or SetHarvestPointCommand:
                ApplyRoutes(command); // SimWorld.Routes
                break;

            case LandCommand land:
                foreach (var unit in OwnedUnits(land.Player, land.UnitIds))
                {
                    if (CanLand(unit))
                        OrderLanding(unit); // SimWorld.Landing
                }

                break;

            case ProduceCommand or CancelProductionCommand or SetRallyPointCommand or BuildCommand or AssistBuildCommand or SellCommand
                or SetProductionLoopCommand or CancelDeliveryCommand:
                ApplyProduction(command);
                break;

            case AddOnCommand or SelfDestructCommand:
                ApplyAddOns(command); // SimWorld.AddOns
                break;

            case SetDayClockCommand clock:
                if (DayClockLocked)
                {
                    Reject(clock.Player, "the length of day is fixed for this game");
                    break;
                }

                SetDayLength(clock.DayLengthTicks); // SimWorld.Rules
                if (clock.TimeOfDay >= 0)
                    SetTimeOfDay(clock.TimeOfDay);
                break;

            case SuperWeaponFireCommand or WeatherControlCommand:
                ApplySuperWeapons(command); // SimWorld.SuperWeapons, SimWorld.Weather
                break;

            case ResearchCommand or CancelResearchCommand or PauseResearchCommand:
                ApplyResearch(command);
                break;

            case BuildWallCommand or BuildBridgeCommand or FlattenCommand or DigTrenchCommand:
                ApplyWorks(command);
                break;

            case RepairCommand or SetAutoRepairCommand or SupplyCommand or RequestSupplyCommand or FetchSupplyCommand or SetSupplyReactionCommand:
                ApplySupport(command);
                break;

            case CaptureCommand or SetAutoCaptureCommand or UpgradeUnitCommand or SetUpgradePartsCommand or RepaintCommand or SetRepaintColorCommand
                or ChangeWeaponCommand or UpgradeAllWeaponsCommand or SetBuildingShieldCommand:
                ApplyRefit(command); // SimWorld.Refit
                break;

            case SetPowerCommand or HeadquartersCommand:
                ApplyPower(command); // power networks, headquarters automation (SimWorld.Power)
                break;

            case DigTunnelCommand dig:
                ApplyDig(dig);
                break;

            case CreatePlatoonCommand or AddToPlatoonCommand or RemoveFromPlatoonCommand or DisposePlatoonCommand or SetPlatoonFormationCommand
                or RotatePlatoonCommand or SetPlatoonTypeCommand or SetPlatoonMovementModeCommand or SetPlatoonLightsCommand or SetPlatoonWallsCommand:
                ApplyPlatoons(command);
                break;

            case HoldPositionCommand or PatrolCommand or EscortCommand or FireAtPointCommand or RetreatCommand or SetStanceCommand or RecordOrdersCommand
                or ExecuteOrdersCommand or SetOrderRepeatCommand:
                ApplyBehaviour(command); // the combat unit scripts' orders and settings (SimWorld.Behaviour)
                break;

            case TravelCommand or SpacePortCreditsCommand or ShipCreditsCommand or TransporterCreditsCommand or LaunchTransporterCommand
                or TransporterMoveCommand or TransporterUnloadCommand or TransporterMoneyCommand or CallTransporterCommand or ActivateLandingZoneCommand:
                ApplyTransport(command);
                break;

            case LayMinesCommand layMines:
                ApplyMines(layMines); // SimWorld.Mines
                break;

            case RequestAllianceCommand or AnswerAllianceCommand or DeclareRelationCommand or GiveMoneyCommand or GiveUnitsCommand:
                ApplyDiplomacy(command); // alliances, relations and gifts (SimWorld.Diplomacy)
                break;

            case SetTeleportDestinationCommand teleport:
                ApplyTeleport(teleport); // SimWorld.Teleport
                break;

            case HarvestCommand harvest:
                foreach (var unit in OwnedUnits(harvest.Player, harvest.UnitIds))
                {
                    if (unit.Stats.Harvest == null)
                        continue;
                    unit.AutoHarvest = true;
                    unit.Harvest = HarvestState.Idle;
                    unit.Order = UnitOrder.Idle;
                    unit.Path.Clear();
                    unit.RepathCountdown = 0; // a new harvest order sets out at once, also from a transporter's stand-by (SimWorld.Containers)
                }

                break;
        }
    }

    /// <summary>
    /// Whether the attack order against <paramref name="target"/> would be taken now (<see cref="OrderAttack"/>): a hostile owner, a weapon,
    /// and no refusal (SimWorld.Behaviour). The HUD's cursor and mark for a building's attack ask this, so they show only what is taken.
    /// A pure query: no state, no random.
    /// </summary>
    public bool TakesAttackOrder(Unit unit, Unit target) =>
        unit.Weapons.Count > 0 && AreHostile(unit.Owner, target.Owner) && !RefusesAttack(unit, target);

    /// <summary>Sends a unit to attack a target (the attack order, also given to platoons by themselves, see SimWorld.PlatoonCombat).</summary>
    private void OrderAttack(Unit unit, Unit target)
    {
        if (!TakesAttackOrder(unit, target))
        {
            if (unit.Weapons.Count == 0 || !AreHostile(unit.Owner, target.Owner))
                return;
            // An aircraft on its way to rearm refuses it (nothing left in its ammunition weapons) but goes on to this target afterwards:
            // the original's platoon repeats its attack order every 60 ticks (units\Platoon.eco), so it would meet it again (SimWorld.Rearm).
            // Only the empty-ammunition refusal counts: an airborne target it cannot hit has nothing to do with the trip, so it leaves
            // the resume target alone.
            if (unit.Order == UnitOrder.Supply && RearmsAtCentres(unit) && !(target.IsAirborne && !CanTargetAir(unit)))
            {
                unit.Behaviour.ReloadResume = ReloadResume.Attack;
                unit.Behaviour.ReloadTarget = target.Id;
            }

            return;
        }

        // The same attack ordered again (a script's or a player's repeated order) keeps its way, like a repeated move: dropping it on every
        // order would give the start up each tick and the unit would never leave its cell.
        var again = unit.Order == UnitOrder.Attack && unit.AttackOrderTargetId == target.Id;
        unit.AttackOrderTargetId = target.Id;
        // The order itself tells where the target is; out of sight the unit heads there (see UpdateMovement).
        unit.AttackLastSeen = target.Position.Cell;
        unit.ChasingLastSeen = false;
        unit.AttackMoving = false;
        unit.AutoHarvest = false;
        unit.Harvest = HarvestState.Idle;
        unit.Order = UnitOrder.Attack;
        unit.RepathCountdown = 0;
        // Another order's way is dropped: a start the unit has not begun to drive is given up by the rule of AdvanceStep (KeepOrGiveUpStart),
        // and the attack plans its own way on this tick, or on the one its turn segment under way ends (UpdateMovementCore). An
        // aircraft's attack run is left alone: a start it has staged is flown to its end, and an attack ordered again must not turn its run back.
        if (!again && unit.Stats.Movement != MovementClass.Air)
        {
            unit.Path.Clear();
            unit.PathIndex = 0;
        }
    }

    private List<Unit> OwnedUnits(int player, IReadOnlyList<int>? ids) =>
        (ids ?? []).Select(Find).Where(u => u is { IsAlive: true, IsJammed: false, DeliveryRole: DeliveryRole.None } && u.Owner == player && // LC building transporters take none
                                            (_transporters.Count == 0 || !IsTransporterUnit(u.Id)) && // the campaign's transporter takes only its own commands
                                            (_orderInApply == null || !RefusesOrder(u, _orderInApply))) // rearming over a pad (SimWorld.Rearm)
            .Cast<Unit>().OrderBy(u => u.Id).ToList();

    /// <summary>Plans a path to <paramref name="goal"/> on <paramref name="layer"/> (default: the unit's own layer).</summary>
    private void PlanPath(Unit unit, (int X, int Y) goal, int? layer = null, bool weighted = false)
    {
        if (Profiler == null)
        {
            PlanPathCore(unit, goal, layer, weighted);
            return;
        }

        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        var expanded = PathExpansions();
        PlanPathCore(unit, goal, layer, weighted);
        Profiler.PathTicks += System.Diagnostics.Stopwatch.GetTimestamp() - started;
        Profiler.PathSearches++;
        Profiler.PathExpanded += PathExpansions() - expanded;
    }

    /// <summary>Cells expanded by every path search so far (profiling).</summary>
    private long PathExpansions() =>
        _pathfinder.TotalExpanded + (_undergroundPathfinder?.TotalExpanded ?? 0) + (_layeredPathfinder?.TotalExpanded ?? 0);

    /// <summary>Plans a unit's path again to where its current one ends, on that layer (a cell on it was closed).</summary>
    private void ReplanToPathEnd(Unit unit) => PlanPath(unit, unit.Path[^1], PathEndLayer(unit));

    /// <summary>
    /// Plans the way to a goal that moves (a chase or an escort, re-planned every so often) again. A unit already on a way keeps counting the
    /// ticks it has waited for a taken cell, so the periodic re-plan does not keep it from planning round a unit that cannot be
    /// pushed or from giving up (SimWorld.Cells.BlockedBy, WaitForCell).
    /// </summary>
    private void Repath(Unit unit, (int X, int Y) goal, int? layer)
    {
        var wait = unit.Path.Count > 0 ? unit.WaitTicks : 0;
        PlanPath(unit, goal, layer);
        unit.WaitTicks = wait;
    }

    private void PlanPathCore(Unit unit, (int X, int Y) goal, int? layer, bool weighted)
    {
        unit.Path.Clear();
        unit.WaitTicks = 0;
        var turning = SuspendTurn(unit);
        var start = WayStart(unit); // a step under way is finished first; a unit still turning for its start plans from its own cell (a pushed one from the cell it is pushed to)
        if (unit.Stats.Movement == MovementClass.Air)
        {
            // Aircraft fly straight over everything: the cells of the straight line to the goal (SimWorld.Air), which never lies in the
            // map's outer margin (SimWorld.Border): the goals are cut to it where they are chosen, and here for any other.
            var onMap = Nav.InBounds(goal.X, goal.Y);
            goal = CutToAirspace(goal);
            if (onMap && goal != start)
                AddStraightLine(unit.Path, start, goal);
            unit.PathIndex = 0;
            KeepOrBreakOffTurn(unit, turning); // an aircraft turns before it stages its start, so TurningForStart is never true for it; kept paired with SuspendTurn all the same
            return;
        }

        // Standing where it cannot move (inside a footprint, on a cliff): out to the nearest open cell first (SimWorld.Access).
        if (EscapeCell(unit) is { } escape)
        {
            unit.Path.Add(escape);
            start = escape;
        }

        PriceUnitsFor(unit); // cells other units hold cost extra (SimWorld.Cells)
        if (!HasUnderground && unit.Layer == SurfaceLayer && (layer ?? SurfaceLayer) == SurfaceLayer)
            _pathfinder.FindPath(start, goal, unit.Stats.Movement, unit.Path, weighted ? PlatoonPathWeight : 100);
        else
            PlanLayeredPath(unit, goal, layer ?? unit.Layer, start);
        PriceUnitsFor(null);
        unit.PathIndex = 0;
        KeepOrBreakOffTurn(unit, turning);
    }

    // ---------------------------------------------------------------- movement

    private void UpdateMovement(Unit unit)
    {
        UpdateMovementCore(unit);
        // A unit that reached the entry point of a cell under way and was not sent on across it (its way ended or turned back, a
        // fight, a platoon's wait, a lift) stops at the cell's centre: it never comes to rest on an edge (SimWorld.Cells).
        if (unit.Rolling && !unit.StepActive)
        {
            if (unit.IsAircraft)
                BeginAirStop(unit);
            else
                BeginStop(unit);
        }

        unit.Rolling = false;
        unit.TurnedOnSpot = false;
        if (unit.IsAircraft && !unit.StepActive && !unit.IsDisabled && HoldsHeight(unit) && FliesInBands(unit))
            HoldHeight(unit); // at rest or waiting in the air: it keeps the height of its band (SimWorld.AirSegments)
    }

    private void UpdateMovementCore(Unit unit)
    {
        if (!unit.IsAlive)
            return; // killed earlier this tick (a script's kill): removed at the end of the step, it neither moves nor orders anything
        if (unit.IsStructure)
        {
            // A building's attack order (the HUD's, a script's AttackCommand) ends by EndsAttackOrder. One
            // out of reach is kept, as the original keeps it until its weapons give up (docs/formats/PAR.md, issue #91).
            if (unit.Order == UnitOrder.Attack && EndsAttackOrder(unit))
                EndAttack(unit);
            return;
        }

        if (unit.DeliveryRole != DeliveryRole.None)
            return; // LC building transporters only go up and down (SimWorld.LcDelivery)
        // A unit turning on the spot for an attack target that is gone ends the attack first, so its start is given up before the step
        // advances when the attack ends with no way on (a push's start is kept; the target check below only looks after the step).
        if (unit.Order == UnitOrder.Attack && !unit.IsDisabled && TurningForStart(unit) && Find(unit.AttackOrderTargetId) is not { IsAlive: true })
            EndAttack(unit);
        // A start the unit has not begun to drive whose way no longer leads through its cell is given up whether the unit is disabled
        // or not (AdvanceStep, which a disabled unit skips, applies the same rule).
        if (unit.StepActive && unit.IsDisabled)
            KeepOrGiveUpStart(unit);
        // A step under way is finished first, whatever the unit is ordered meanwhile (it cannot stop between two cells).
        if (unit.StepActive && !unit.IsDisabled && AdvanceStep(unit))
            return;
        if (UpdateLift(unit))
            return; // riding a tunnel entrance's lift
        if (unit.IsDisabled)
            return; // electronics knocked out (ion/electro hit)
        if (unit.BuildArm != BuildArmPhase.Down)
            return; // a builder drives off once its crane is down (SimWorld.BuildArm)
        if (unit.PlatoonHoldTick == Tick)
            return; // a platoon member waiting for the one ahead of it (SimWorld.PlatoonMovement)
        if (unit.Order == UnitOrder.Attack)
        {
            // An aircraft on its way down that attacks gives the landing up and fights from the air, as the shipped helicopter
            // script attacks from its idle state (units\Helicopter.eco S0); a landed one fires from the ground (SimWorld.Landing).
            if (unit.AirPhase is AirPhase.Descending or AirPhase.Low)
                unit.AirPhase = AirPhase.Flying;
            else
                LeavePad(unit); // an attack taken over a switched-off pad flies on: the pad phase would hold the aircraft there while the target is in range [port]
            var target = Find(unit.AttackOrderTargetId);
            if (target is not { IsAlive: true } || EndsAttackOrder(unit))
            {
                EndAttack(unit);
                return;
            }

            if (!IsVisibleTo(unit.Owner, target))
            {
                // Out of sight: head for where it was last seen; give up there if it is still hidden.
                if (!unit.ChasingLastSeen)
                {
                    unit.ChasingLastSeen = true;
                    PlanPath(unit, unit.AttackLastSeen, target.Layer);
                }
                else if (unit.Path.Count == 0)
                {
                    EndAttack(unit);
                    return;
                }
            }
            else
            {
                if (unit.ChasingLastSeen)
                    unit.RepathCountdown = 0;
                unit.ChasingLastSeen = false;
                unit.AttackLastSeen = target.Position.Cell;

                // Close in until a weapon can fire at the target (in range, the line of fire clear), re-planning as it
                // moves (through tunnel entrances when it is on the other layer). Aircraft on attack runs fly their own way
                // (SimWorld.Behaviour).
                if (UpdateAttackRun(unit, target))
                {
                }
                else if (CanEngage(unit, target))
                {
                    unit.Path.Clear();
                    if (unit.AirPhase == AirPhase.Climbing)
                        UpdateAirPhase(unit); // a take-off is finished first: the climb holds the ground cell and the aircraft is airborne
                    return;
                }
                else if (--unit.RepathCountdown <= 0)
                {
                    Repath(unit, target.Position.Cell, target.Layer);
                    unit.RepathCountdown = RepathInterval;
                    // In range, but the terrain hides the target and no way leads any closer (up on a cliff): give up
                    // instead of waiting there for ever, and likewise when a building that is not hostile (own, allied, neutral) stands
                    // first in the line (it never moves). A unit standing in the line is no reason: it moves or goes, and an enemy building takes the shot.
                    if (unit.Path.Count == 0 && target.Layer == unit.Layer && InRange(unit, target, MaxRangeOf(unit)) &&
                        (TerrainHides(unit, target) || OwnBuildingHolds(unit, target)))
                    {
                        EndAttack(unit);
                        return;
                    }
                }
            }
        }

        if (unit.Stats.Movement == MovementClass.Air)
        {
            if (unit.Path.Count == 0 && unit.Order == UnitOrder.Move)
                unit.Order = UnitOrder.Idle; // a move to its own cell: nothing to fly, also for one on the ground or on the pad
            if (unit.Rolling && unit.Path.Count == 0)
                return; // on the edge of its cell: it stops at the centre before it lands or settles (UpdateMovement)
            if (UpdateAirPhase(unit))
                return; // landing, on the ground or taking off (SimWorld.Landing)
        }

        if (unit.Path.Count == 0)
        {
            if (unit.Order == UnitOrder.Move)
                unit.Order = UnitOrder.Idle;
            if (unit.Order == UnitOrder.Idle && unit.Stats.Movement == MovementClass.Air)
                SettleAirBand(unit); // a pushed aircraft sinks back to its cruising height
            else if (unit.Order == UnitOrder.Idle)
                EscapeIfBlocked(unit); // standing where it cannot move: out to open ground (SimWorld.Access)
            return;
        }

        var (cx, cy) = unit.Path[unit.PathIndex];
        if (unit.Stats.Movement != MovementClass.Air && !NavFor(unit.Layer).IsPassable(cx, cy, unit.Stats.Movement))
        {
            // The cell ahead was closed after the path was planned (a building, wall or fence put on it): plan again to the
            // same goal instead of driving through it.
            ReplanToPathEnd(unit);
            if (unit.Path.Count == 0 || !NavFor(unit.Layer).IsPassable(unit.Path[0].X, unit.Path[0].Y, unit.Stats.Movement))
            {
                unit.Path.Clear();
                if (unit.Order == UnitOrder.Move)
                    unit.Order = UnitOrder.Idle;
                return;
            }

            (cx, cy) = unit.Path[unit.PathIndex];
        }

        if (unit.Stats.Movement != MovementClass.Air)
        {
            StepGround(unit);
            return;
        }

        StepAir(unit); // aircraft fly cell by cell too, in height bands (SimWorld.Air)
    }

    /// <summary>
    /// Whether a unit's attack order is over: its target is destroyed, or no longer hostile (an alliance since the order). A building's
    /// also when it would refuse the order now: an aircraft that took off, which it cannot hit (RefusesAttack) [port].
    /// </summary>
    private bool EndsAttackOrder(Unit unit) =>
        Find(unit.AttackOrderTargetId) is not { IsAlive: true } target || !AreHostile(unit.Owner, target.Owner) ||
        (unit.IsStructure && RefusesAttack(unit, target));

    /// <summary>Ends an attack (target down, no longer hostile or lost from sight): an attack-move continues to its destination, otherwise idle.</summary>
    private void EndAttack(Unit unit)
    {
        if (EndEngagement(unit))
            return; // a fight the unit's script started: the next enemy, the way back, the patrol or escort (SimWorld.Behaviour)
        unit.AttackOrderTargetId = 0;
        unit.ChasingLastSeen = false;
        if (unit.AttackMoving)
        {
            unit.Order = UnitOrder.Move;
            PlanPath(unit, unit.AttackMoveGoal, unit.AttackMoveLayer);
            return;
        }

        unit.Order = UnitOrder.Idle;
        unit.Path.Clear();
    }

    // ---------------------------------------------------------------- combat

    /// <summary>Extra cells beyond weapon range within which idle units notice enemies and close in.</summary>
    public static readonly Fix AcquisitionBonus = Fix.FromInt(4);

    /// <summary>
    /// Units on an attack-move (the port's own order) engage the nearest enemy they can see on the way, moving into range if
    /// necessary. Idle units follow their unit script instead (SimWorld.Behaviour).
    /// </summary>
    private void AutoEngage(Unit unit)
    {
        var attackMoving = unit.Order == UnitOrder.Move && unit.AttackMoving;
        if ((unit.Order != UnitOrder.Idle && !attackMoving) || unit.Weapons.Count == 0 || !unit.IsAlive || unit.IsStructure || unit.IsDisabled)
            return;
        if (OnlyEmptyAmmunition(unit))
            return; // nothing left to fire until supplied (SimWorld.Support)
        if (unit.PlatoonId != 0 && PlatoonDecidesTargets(unit))
            return; // its platoon looks for targets and chases them as a group (SimWorld.PlatoonCombat)

        // Something to fire at from here: the weapons phase takes it. Otherwise close in on the nearest enemy, also one in
        // range that the ground hides (the original's units move until the line of fire is clear).
        if (NearestEnemy(unit, MaxRangeOf(unit), engageable: true) != null)
            return;
        var target = NearestEnemy(unit, MaxRangeOf(unit) + AcquisitionBonus);
        if (target == null || !CanChase(unit, target))
            return;

        unit.Order = UnitOrder.Attack;
        unit.AttackOrderTargetId = target.Id;
        unit.AttackLastSeen = target.Position.Cell;
        unit.ChasingLastSeen = false;
        unit.RepathCountdown = 0;
    }

    // NearestEnemy (with the spatial index used by the auto-engage and weapon phases): see SimWorld.Spatial.

    private void UpdateWeapons(Unit unit)
    {
        if (unit.Weapons.Count == 0 || !unit.IsAlive || unit.UnderConstruction)
            return;
        if (!unit.HasPower)
        {
            // A building without power runs only its reduced update: no weapons (Earth2150.exe 0x4254A1 → 0x40EAF0; SimWorld.Power).
            unit.TargetId = 0;
            return;
        }

        if (unit.Order == UnitOrder.FireAtPoint && !unit.IsStructure)
        {
            unit.TargetId = 0;
            UpdateGroundFireWeapons(unit); // firing at a ground point (SimWorld.Behaviour)
            return;
        }

        var target = SelectTarget(unit);
        unit.TargetId = target?.Id ?? 0;
        // Standing units turn to a target their guns cannot traverse to (ships; the unit scripts' CallTurnToAngle).
        if (target != null && (unit.Stats.Movement == MovementClass.Naval || HasCombatScript(unit)))
            BringGunsToBear(unit, target); // SimWorld.Naval

        // Turrets turn to the target's aim point (a building's hit-target marker nearest to the unit, see AimPointOf).
        var (aim, aimHeight) = target != null ? AimPointOf(unit.Position, target) : (FixVec2.Zero, Fix.Zero);
        var toAim = aim - unit.Position;
        var absoluteAim = target != null ? BinaryAngle.Atan2(toAim.Y, toAim.X) : 0;
        for (var i = 0; i < unit.Weapons.Count; i++)
        {
            var weapon = unit.Weapons[i];
            var stats = weapon.Stats;
            if (weapon.Cooldown > 0)
                weapon.Cooldown--;
            RechargeWeapon(weapon);
            // A held beam (lasers, electro): busy until it has lasted its time, broken off when its target is gone (Combat.WeaponPace).
            // The turret keeps tracking while the beam is held; only the weapon's own pace is busy.
            var busy = weapon.BeamHold > 0 && WeaponPace.StepBeam(weapon, DelayAfterBeam(unit, stats), BeamTargetGone(weapon));
            if (unit.IsDisabled)
                continue;
            // Aim: desired yaw relative to the mount centre, limited by the mount's traverse; idle turrets re-centre.
            var desiredRelative = 0;
            if (target != null)
            {
                desiredRelative = BinaryAngle.Delta(unit.Heading + stats.MountYaw, absoluteAim);
                if (stats.YawHalfRange < 32768)
                    desiredRelative = System.Math.Clamp(desiredRelative, -stats.YawHalfRange, stats.YawHalfRange);
            }

            weapon.TurretYaw = BinaryAngle.TurnTowards(weapon.TurretYaw, desiredRelative, stats.TurnRate);
            if (busy)
                continue;

            if (target == null || !target.IsAlive || (target.IsAirborne && !stats.CanTargetAir) || stats.NoUnitTargets)
            {
                // (silos' missiles and anti-missile weapons never fire at units: SimWorld.SuperWeapons)
                if (weapon.AimedAt != 0)
                    WeaponPace.Retarget(weapon, 0);
                continue;
            }

            if (weapon.AimedAt != target.Id)
                WeaponPace.Retarget(weapon, target.Id); // a new target: aim anew (Combat.WeaponPace)
            var faces = System.Math.Abs(BinaryAngle.Delta(unit.Heading + stats.MountYaw + weapon.TurretYaw, absoluteAim)) <= AimTolerance;
            if (!weapon.Aimed)
            {
                // Aiming (the original's state 4): facing the target, the weapon looks on the next tick with the original's pace.
                if (!faces)
                    continue;
                WeaponPace.Aim(weapon, target.Id, unit.Position, HeightOf(unit), aim, HeightOfAim(target, aim, aimHeight));
                if (stats.RecheckTicks > 1)
                    continue;
            }
            else
            {
                // Aimed (state 3): it looks only every RecheckTicks ticks, and turns again when either side moved a quarter cell.
                if (!WeaponPace.Looks(weapon))
                    continue;
                if (WeaponPace.Moved(weapon, unit.Position, HeightOf(unit), aim, HeightOfAim(target, aim, aimHeight)) && stats.ReAimsOnMove)
                {
                    WeaponPace.Unaim(weapon);
                    continue;
                }

                if (!faces)
                {
                    WeaponPace.Unaim(weapon); // the port's own check: never a shot where the barrel does not point
                    continue;
                }
            }

            if (!IsReady(weapon))
                continue;
            // In range from the barrel, and the ground leaves the line of fire clear (SimWorld.LineOfFire).
            if (WeaponDistance(unit, stats, target, aim, aimHeight) > RangeOf(unit, stats))
                continue;
            // The line of fire: clear, or an enemy standing first in it takes the shot; anything else holds it (SimWorld.LineOfFire).
            if (ShotTarget(unit, stats, target, aim, aimHeight) is not { } shotAt)
                continue;
            if (shotAt == target)
                Fire(unit, i, weapon, target, aim, aimHeight, target.Id);
            else
            {
                var (inLine, inLineHeight) = AimPointOf(unit.Position, shotAt);
                Fire(unit, i, weapon, shotAt, inLine, inLineHeight, target.Id);
            }
        }
    }

    /// <summary>
    /// The ordered target if any; otherwise keep the current target while a weapon can fire at it, else the nearest
    /// enemy a weapon can fire at (in range, the line of fire clear). Only targets the unit's side can see are engaged.
    /// </summary>
    private Unit? SelectTarget(Unit unit)
    {
        // An ordered target that is no longer hostile (an alliance since the order) is not fired at; the order ends on the same tick
        // (EndsAttackOrder).
        if (unit.AttackOrderTargetId != 0 && Find(unit.AttackOrderTargetId) is { IsAlive: true } ordered && ordered.Layer == unit.Layer &&
            IsVisibleTo(unit.Owner, ordered) && AreHostile(unit.Owner, ordered.Owner))
            return ordered;
        // A unit holding its position or answering its attacker fires at the script's target; on "Verteidigung" and
        // "Feuerpause", and idle artillery, the weapons pick nothing themselves (SimWorld.Behaviour).
        if (ScriptFireTarget(unit) is { } scripted)
            return scripted;
        if (!FiresAtWill(unit))
            return null;
        if (unit.PlatoonId != 0 && PlatoonFocus(unit) is { } focus && CanEngage(unit, focus))
            return focus; // every member that can fire at the platoon's target does (SimWorld.PlatoonCombat)

        if (unit.TargetId != 0 && Find(unit.TargetId) is { IsAlive: true } current && current.Layer == unit.Layer && IsVisibleTo(unit.Owner, current) &&
            AreHostile(unit.Owner, current.Owner) && CanEngage(unit, current))
            return current;

        return NearestEnemy(unit, MaxRangeOf(unit), engageable: true);
    }

    // InRange, WeaponDistance and the line of fire: see SimWorld.LineOfFire.

    private void RemoveDestroyed()
    {
        for (var i = 0; i < _units.Count; i++)
        {
            var unit = _units[i];
            if (unit.IsAlive)
                continue;
            if (unit.PlatoonId != 0)
                LeavePlatoon(unit, died: !unit.Sold, silent: false);
            if (!unit.Sold)
                _events.Add(new UnitDestroyed(Tick, unit.Id, unit.TypeId, unit.Owner, unit.Position, unit.LastAttackerId, unit.Layer));
            ReleaseFootprint(unit);
            // A building gone leaves its ground (a site as far as it got) and the costs around it are derived again (SimWorld.SiteGround); after the footprint is free, so units replan through it.
            ReleaseBuildingGround(unit);
            _byId.Remove(unit.Id);
            _units.RemoveAt(i--);
        }
    }

    // ---------------------------------------------------------------- helpers

    /// <summary>
    /// Goal cells for a group, one per unit in order, spread separately per movement class
    /// (<see cref="FormationCells(int, int, int, int, MovementClass)"/>): ships and hover units get cells they can stand on
    /// (water for ships), aircraft any cell (issue #62: they fly over terrain, water and buildings, so their cells are the plain
    /// square rings around the target), everything else ground cells.
    /// The original spreads nothing when it hands the order out: a click gives the same single cell to all selected units of the
    /// player (Earth2150.exe 0x4889F0 → 0x491770 → 0x4C86B0, the same order object through vtable +1392), with no look at terrain
    /// or movement class. What the unit's handler behind +1392 and its script do with the cell was not read, nor how aircraft share
    /// a crowded cell on arrival: the landing's descent to a free band (0x4B1B70) and a neighbouring cell with room that the
    /// planner (0x4AE810 → 0x4B4C30) may pick are candidates, read only in pieces. The port gives every unit its own
    /// cell up front instead; for aircraft that cell ignores what lies under it, as aircraft fly over everything (SimWorld.Air).
    /// </summary>
    private List<(int X, int Y)> FormationCells(int tx, int ty, IReadOnlyList<Unit> units, int layer)
    {
        Span<int> counts = stackalloc int[MovementClassCount];
        var goals = new List<(int X, int Y)>(units.Count);
        for (var i = 0; i < units.Count; i++)
        {
            counts[(int)units[i].Stats.Movement]++;
            goals.Add((tx, ty));
        }

        // One spread per movement class, its cells handed to the class's units in their order.
        for (var movement = 0; movement < MovementClassCount; movement++)
        {
            if (counts[movement] == 0)
                continue;
            var cells = FormationCells(tx, ty, counts[movement], layer, (MovementClass)movement);
            var next = 0;
            for (var i = 0; i < units.Count; i++)
            {
                if ((int)units[i].Stats.Movement == movement)
                    goals[i] = cells[next++];
            }
        }

        return goals;
    }

    /// <summary>The number of <see cref="MovementClass"/> values (Ground, Hover, Naval, Air).</summary>
    private const int MovementClassCount = (int)MovementClass.Air + 1;

    /// <summary>How far (cells) group goals spread around a target at most.</summary>
    private const int FormationRadius = 64;

    /// <summary>
    /// Distinct passable cells around a target on a layer, nearest first, so groups don't stack on one cell. "Nearest" is
    /// by way, not by air: rings of cells a unit can drive to from the target (<see cref="NavGrid.CanStep"/>; each ring
    /// row by row), starting from the target or, when a unit cannot stand there, from the passable cells of the nearest
    /// ring around it. On open ground these are exactly the square rings around the target; next to a river, a cliff or
    /// a wall the group stays on the target's side instead of being sent round to the far one. Only when the target's
    /// area is too small for the group do the remaining units take the nearest cells by air (as close as they get).
    /// Targets off the map count from the nearest edge cell; for aircraft the map ends at its outer margin (SimWorld.Border).
    /// </summary>
    private List<(int X, int Y)> FormationCells(int tx, int ty, int count, int layer, MovementClass movement)
    {
        var nav = NavFor(layer);
        tx = System.Math.Clamp(tx, 0, nav.Width - 1);
        ty = System.Math.Clamp(ty, 0, nav.Height - 1);
        var air = movement == MovementClass.Air;
        if (air)
            (tx, ty) = CutToAirspace((tx, ty));
        var cells = new List<(int X, int Y)>(count);
        if (count <= 0)
            return cells;

        var seen = new HashSet<(int X, int Y)>();
        var ring = new List<(int X, int Y)>();
        for (var radius = 0; ring.Count == 0 && radius < FormationRadius; radius++)
        {
            for (var dy = -radius; dy <= radius; dy++)
            {
                for (var dx = -radius; dx <= radius; dx++)
                {
                    if (System.Math.Max(System.Math.Abs(dx), System.Math.Abs(dy)) == radius && Usable(tx + dx, ty + dy))
                        ring.Add((tx + dx, ty + dy));
                }
            }
        }

        foreach (var cell in ring)
            seen.Add(cell);
        var next = new List<(int X, int Y)>();
        for (var depth = 0; ring.Count > 0 && cells.Count < count && depth < FormationRadius; depth++)
        {
            ring.Sort((a, b) => a.Y != b.Y ? a.Y.CompareTo(b.Y) : a.X.CompareTo(b.X));
            next.Clear();
            foreach (var (x, y) in ring)
            {
                if (cells.Count < count)
                    cells.Add((x, y));
                for (var d = 0; d < 8; d++)
                {
                    int dx = Pathfinder.DirectionX[d], dy = Pathfinder.DirectionY[d];
                    if (Usable(x + dx, y + dy) && nav.CanStep(x, y, dx, dy, movement) && seen.Add((x + dx, y + dy)))
                        next.Add((x + dx, y + dy));
                }
            }

            (ring, next) = (next, ring);
        }

        // The target's area is too small for the group: the rest go as close as they get, by air.
        var taken = cells.Count < count ? cells.ToHashSet() : null;
        for (var radius = 0; cells.Count < count && radius < FormationRadius; radius++)
        {
            for (var dy = -radius; dy <= radius && cells.Count < count; dy++)
            {
                for (var dx = -radius; dx <= radius && cells.Count < count; dx++)
                {
                    if (System.Math.Max(System.Math.Abs(dx), System.Math.Abs(dy)) == radius && Usable(tx + dx, ty + dy) &&
                        taken!.Add((tx + dx, ty + dy)))
                        cells.Add((tx + dx, ty + dy));
                }
            }
        }

        while (cells.Count < count)
            cells.Add((tx, ty));
        return cells;

        bool Usable(int x, int y) => nav.IsPassable(x, y, movement) && (!air || InAirspace(x, y));
    }

    /// <summary>FNV-1a hash of the full simulation state, for desync detection and tests.</summary>
    public ulong StateHash()
    {
        var hash = 14695981039346656037UL;
        void Mix(long v)
        {
            for (var i = 0; i < 8; i++)
            {
                hash ^= (byte)(v >> (i * 8));
                hash *= 1099511628211UL;
            }
        }

        Mix(Tick);
        Mix((long)Random.State);
        foreach (var unit in _units)
        {
            Mix(unit.Id);
            Mix(unit.Position.X.Raw);
            Mix(unit.Position.Y.Raw);
            Mix(unit.Heading);
            Mix(unit.Layer);
            Mix(unit.LiftTicks);
            Mix(unit.Hp);
            Mix(unit.Shield);
            Mix(unit.Temperature);
            Mix(unit.Electronics);
            Mix((int)unit.Order);

            Mix(unit.PathIndex);
            if (unit.StepActive)
            {
                Mix(unit.StepFrom.X); // where a segment starts (its curve, the cell held) and how long it lasts decide the next ticks too
                Mix(unit.StepFrom.Y);
                Mix(unit.StepTo.X);
                Mix(unit.StepTo.Y);
                Mix(unit.StepDuration);
                Mix(unit.StepRemaining);
                if (unit.StepKind != StepKind.Plain)
                {
                    Mix((int)unit.StepKind);
                    Mix(unit.StepEntryOctant);
                    if (unit.StepForced)
                        Mix(-1); // a pushed unit's start (needs no way through its cell)
                }
            }

            if (unit.TurnTicks > 0)
            {
                Mix(unit.TurnTicks); // the segment of a turn on the spot under way: it decides the next ticks, also after the start was given up
                Mix(unit.TurnHeading);
            }

            if (unit.WaitTicks != 0)
                Mix(unit.WaitTicks);
            if (unit.AirBand != CruiseBand)
                Mix(unit.AirBand);
            if (unit.StepActive && unit.AirBandFrom != CruiseBand)
                Mix(unit.AirBandFrom);
            if (unit.IsAircraft)
            {
                Mix(unit.AirHeight); // the change of height sets how long the next segments take (SimWorld.AirSegments)
                if (unit.StepActive)
                {
                    Mix(unit.AirHeightFrom);
                    Mix(unit.AirHeightTo);
                }
            }

            if (unit.AirPhase != AirPhase.Flying)
            {
                Mix((int)unit.AirPhase); // landing, on the ground or taking off (SimWorld.Landing)
                Mix(unit.AirTimer);
            }

            if (unit.RouteSet || unit.RouteSource != 0 || unit.RouteDestination != 0 || unit.HarvestPointSet)
            {
                Mix((unit.RouteSet ? 1 : 0) | (unit.HarvestPointSet ? 2 : 0)); // the unit's route (SimWorld.Routes)
                Mix(unit.RouteSource);
                Mix(unit.RouteDestination);
                if (unit.HarvestPointSet)
                {
                    Mix(unit.HarvestCell.X);
                    Mix(unit.HarvestCell.Y);
                }
            }
            Mix(unit.TargetId);
            // The ordered target decides when a building's attack order ends (EndsAttackOrder), also while its own target is none (no
            // power): mixed only for a building with an order, so games without one hash as before (a vehicle's is not mixed, as before).
            if (unit.IsStructure && unit.AttackOrderTargetId != 0)
                Mix(unit.AttackOrderTargetId);
            Mix(unit.Containers);
            Mix(unit.UnderConstruction ? 1 : 0);
            Mix(unit.BuildProgress.Raw);
            // A builder's building whose site is not up yet (SimWorld.PlannedSites): mixed only while the plan is live (as captured).
            if (LivePlanOf(unit) is { } plan)
            {
                Mix(plan.X);
                Mix(plan.Y);
                Mix(plan.Heading);
                foreach (var c in plan.Blueprint)
                    Mix(c);
                // Its countdown decides the tick the site goes up (the path's own while it drives, the money wait beside the site), so
                // two worlds that differ in it would part later.
                Mix(unit.RepathCountdown);
            }
            // A builder's crane (SimWorld.BuildArm) decides when it works and drives off: mixed only while it is out.
            if (unit.BuildArm != BuildArmPhase.Down)
            {
                Mix((int)unit.BuildArm);
                Mix(unit.BuildArmTicks);
            }
            // The ground under buildings (SimWorld.SiteGround): mixed only when levelled, so worlds without terrain hash as before.
            if (unit.GroundLevel != NoGroundLevel)
            {
                Mix(unit.GroundLevel);
                Mix(unit.LevelStep);
            }
            Mix(unit.ProductionProgress.Raw);
            Mix(unit.QueueInternal.Count);
            // A building's destination (SetRallyPointCommand): mixed only when set, so worlds without one hash as before.
            if (unit.RallyPoint is { } rallyPoint)
            {
                Mix(rallyPoint.X);
                Mix(rallyPoint.Y);
                Mix(unit.RallyLayer);
            }
            Mix(unit.WorkProgress.Raw);
            Mix((int)unit.Harvest);
            // ED's container cycle (SimWorld.Containers), mixed only when set, so hashes of games without it stay as they were.
            if (unit.Grab != GrabPhase.None || unit.CraneTicks != 0 || unit.ContainerLockHolder != 0 || unit.NextLoadingPoint || unit.HarvestFacing >= 0)
            {
                Mix((int)unit.Grab);
                Mix(unit.GrabTicks);
                Mix(unit.CraneTicks);
                Mix(unit.ContainerLockHolder);
                Mix(unit.ContainerLockTick);
                Mix(unit.NextLoadingPoint ? 1 : 0);
                Mix(unit.HarvestFacing);
            }

            // A harvester or transporter waiting to set out again (SimWorld.Economy, SimWorld.Containers) decides by its countdown, so
            // it is mixed while it waits. Only then: the countdowns of chases, builders and supply units are not mixed, and those games
            // hash as they did.
            if (unit.Stats.Harvest != null && unit.Harvest == HarvestState.Idle && unit.RepathCountdown != 0)
                Mix(unit.RepathCountdown);

            // Add-ons, batteries, self-destruction, the production loop and the unit limit (SimWorld.AddOns, SimWorld.UnitLimit):
            // mixed only when set, so hashes of games without them stay as they were.
            if (unit.AddOnOf != 0 || unit.StoredEnergy != 0 || unit.SelfDestructTicks != 0 || unit.ProductionLoop || unit.LimitValue != 0 || unit.LimitReserved != 0)
            {
                Mix(unit.AddOnOf);
                Mix(unit.StoredEnergy);
                Mix(unit.SelfDestructTicks);
                Mix(unit.ProductionLoop ? 1 : 0);
                Mix(unit.LimitValue);
                Mix(unit.LimitReserved);
            }

            foreach (var weapon in unit.Weapons)
            {
                Mix(weapon.TurretYaw);
                Mix(weapon.Cooldown);
                Mix(weapon.Ammo);
                Mix(weapon.RechargeTicks);
                // The pace (Combat.WeaponPace): only while the weapon aims or holds a beam, so weapons at rest hash as before.
                if (!WeaponPace.AtRest(weapon))
                {
                    Mix(weapon.Wake);
                    Mix(weapon.Aimed ? 1 : 0);
                    Mix(weapon.AimedAt);
                    Mix(weapon.AimFrom.X.Raw);
                    Mix(weapon.AimFrom.Y.Raw);
                    Mix(weapon.AimTo.X.Raw);
                    Mix(weapon.AimTo.Y.Raw);
                    Mix(weapon.AimToHeight.Raw);
                    Mix(weapon.BeamHold);
                    Mix(weapon.BeamTargetId);
                    Mix(weapon.AimFromHeight.Raw);
                }
            }
        }

        Mix(Resources.Hash());
        // The clock sets the solar power, night sight and the air's temperature (with it the units' laser heat,
        // SimWorld.AmbientTemperature); its length of day too, when it is not the original's (SimWorld.Rules).
        if (ClockOffset != 0)
            Mix(0x54454D50L + ClockOffset);
        if (DayLengthTicks != TicksPerDay)
            Mix(0x4441594CL + DayLengthTicks);
        // The tick origin decides when the next clock tick comes, but only at a length of day other than the original's and
        // with the clock running (at the original's length the tick is the clock tick, SimWorld.ScaledTicks): the campaign's
        // mission world has an origin there too, so its hash stays as it was.
        if (DayLengthTicks is not (TicksPerDay or 0) && ClockTickOrigin != 0)
            Mix(0x4F52494720L + ClockTickOrigin);
        // The season too (issue #89): it decides the units' base laser heat, and is saved even without super weapons.
        Mix(0x534541534FL + Season);
        if (OriginalUnitLimit)
            Mix(0x4C494D4954); // the launch setting (SimWorld.UnitLimit): a game with it differs from one without
        if (RulesHash() is var playRules and not 0)
            Mix(playRules); // the launch's rules, Original or Blue Heat Port (SimWorld.Rules); only when set
        Mix(WorksHash());
        Mix(UndergroundHash());
        Mix(SupportHash());
        if (RefitHash() is var refit and not 0)
            Mix(refit); // take-over, repaint and upgrade state, weapon changes (SimWorld.Refit); only when set
        if (TransportHash() is var transport and not 0)
            Mix(transport); // only games with several worlds have transport state (single-world hashes stay as they were)
        if (StealthHash() is var stealth and not 0)
            Mix((long)stealth); // hidden, detected and jammed marks, teleporter connections (SimWorld.Stealth, SimWorld.Teleport); only when set
        if (DarkHash() is var dark and not 0)
            Mix((long)dark); // vehicles dark at night and who sees them, as of the last vision pass (SimWorld.Visibility); only when set
        if ((Rules & PlayRules.NightSight) != 0 && _visionDirty)
            Mix(0x56495344495254); // a vision pass due on the next tick decides the dark marks anew (SimWorld.Visibility); only with night sight
        if (ExperienceHash() is var experience and not 0)
            Mix((long)experience); // kills, levels and banner marks (SimWorld.Experience); only once anyone has some
        if (MineHash() is var mines and not 0)
            Mix((long)mines); // mines and minelayers at work (SimWorld.Mines)
        if (ArtefactHash() is var artefacts and not 0)
            Mix((long)artefacts); // only worlds with artefacts (SimWorld.Artefacts)
        if (GameRulesHash() is var rules and not 0)
            Mix((long)rules); // only game types that changed the rules (SimWorld.GameRules)
        if (SuperWeaponsHash() is var super and not 0)
            Mix(super); // super weapons, their missiles and the weather; only once there are any (SimWorld.SuperWeapons)
        if (BehaviourHash() is var behaviour and not 0)
            Mix(behaviour); // unit scripts' settings, fights, patrols, escorts, order lists, computer players (SimWorld.Behaviour)
        if (DiplomacyHash() is var diplomacy and not 0)
            Mix((long)diplomacy); // relations, offers and gifts once a diplomacy command changed something (SimWorld.Diplomacy)
        if (PowerHash() is var power and not 0)
            Mix(power); // power networks, switched-off buildings, headquarters automation (SimWorld.Power)
        if (PlatoonHash() is var platoons and not 0)
            Mix(platoons); // likewise only games that made a platoon
        if (DeliveryHash() is var deliveries and not 0)
            Mix(deliveries); // LC building queues and deliveries (SimWorld.LcDelivery); only once an LC building was ordered
        foreach (var player in _players.Values.OrderBy(p => p.Id))
        {
            Mix(player.Id);
            Mix(player.Money);
            Mix(0L); // the current topic's progress until research was paid in parts: now in the research hash below
            Mix(player.Research.Completed.Count);
            Mix(player.Research.Queue.Count);
        }

        if (ResearchQueueHash() is var researchQueue and not 0)
            Mix((long)researchQueue); // research topics, queues and their payment (SimWorld.Research); only for players with any

        foreach (var projectile in _projectiles)
        {
            Mix(projectile.Id);
            Mix(projectile.Position.X.Raw);
            Mix(projectile.Position.Y.Raw);
            if (projectile.Flight != ShotFlight.Legacy)
            {
                // The original's flights (SimWorld.Projectiles): only where they are, so legacy shots keep their old hashes.
                Mix(projectile.Height.Raw);
                Mix(projectile.Velocity.X.Raw ^ (projectile.Velocity.Y.Raw << 1) ^ (projectile.VelocityUp.Raw << 2));
                Mix(((long)projectile.Age << 32) | ((long)projectile.TicksLeft << 8) | projectile.Phase);
                Mix(((long)projectile.Yaw << 32) ^ ((long)projectile.Pitch << 16) ^ projectile.Dealt ^ ((long)projectile.TargetUnitId << 40));
                // The rest that decides what it does next or what it deals.
                Mix(((long)projectile.Flight << 32) | (uint)projectile.PitchStep);
                Mix(((long)projectile.PhaseTicks << 32) | (uint)projectile.GuidanceTicks);
                Mix(((long)(projectile.Near ? 1 : 0) << 32) | (uint)projectile.WeaponIndex);
                Mix(projectile.Remaining.Raw);
                Mix(projectile.Target.X.Raw);
                Mix(projectile.Target.Y.Raw);
                Mix(projectile.TargetHeight.Raw);
                Mix(((long)projectile.Damage << 32) | (uint)projectile.Count);
                Mix(projectile.AreaRadius.Raw);
                Mix(((long)projectile.Owner << 32) | (uint)projectile.ShooterId);
                Mix(projectile.AimTargetId); // a beam ends when its shooter takes another target
                Mix(((long)projectile.Layer << 32) | (uint)StableHash(projectile.ShooterType)); // the type decides which weapon a restored shot finds again
                Mix(StableHash(projectile.Weapon.Id)); // and the weapon's id which of the type's weapons (a beam breaks when its shooter no longer carries it)
                Mix(projectile.Origin.X.Raw);
                Mix(projectile.Origin.Y.Raw);
                Mix(projectile.OriginHeight.Raw);
                if (projectile.Flight == ShotFlight.Ballistic)
                {
                    // The path is rebuilt from these when a snapshot is restored (the rest of it follows from the weapon).
                    Mix(projectile.Path.ToHeight.Raw);
                    Mix(((long)projectile.Path.Pitch << 1) | (projectile.Path.Ramp ? 1L : 0L));
                }

                Mix(projectile.Struck?.Count ?? 0);
                if (projectile.Struck is { } struck)
                {
                    for (var i = 0; i < struck.Count; i++)
                        Mix(struck[i]); // which units, not only how many: in the order they were struck
                }
            }
        }

        if (LinkedHash is { } linked)
            Mix((long)linked());
        return hash;
    }

    /// <summary>
    /// State of other worlds that belong to the same game and step in lockstep with this one (a campaign mission's home
    /// base world and the transfers between them, see Earth2150.Mission.Campaigns.CampaignWorldLink), mixed into
    /// <see cref="StateHash"/>: checkpoints, saves and replays then cover the whole game. Null for a single world.
    /// </summary>
    public Func<ulong>? LinkedHash { get; set; }
}
