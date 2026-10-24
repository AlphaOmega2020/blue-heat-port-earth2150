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
    private static readonly Fix ArrivalTolerance = Fix.FromRatio(60, 100);
    private const int StuckThreshold = 10;
    private static readonly Fix WaypointTolerance = Fix.FromRatio(40, 100);
    /// <summary>Turret aim tolerance before a weapon fires (binary angle, about 5.6Â°).</summary>
    private const int AimTolerance = 1024;
    private const int RepathInterval = 20;

    private readonly List<Unit> _units = [];
    private readonly Dictionary<int, Unit> _byId = new();
    private readonly List<Projectile> _projectiles = [];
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
        ReplanThrough(unit.Footprint, layer); // units whose way it now blocks plan around it
        return unit;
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
        unit.SupplyStock = unit.Stats.Supply?.Capacity ?? 0; // supply transporters leave the factory loaded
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
            AutoEngage(unit);
        _spatialValid = false;
        t = Mark(profiler, Diagnostics.SimProfiler.Phase.AutoEngage, t);
        if (_platoonOrder.Count > 0)
            UpdatePlatoons(); // chunks of path for marching platoons, members stepping to their places (SimWorld.PlatoonMovement)
        t = Mark(profiler, Diagnostics.SimProfiler.Phase.Platoons, t);
        foreach (var unit in _units)
            UpdateMovement(unit);
        t = Mark(profiler, Diagnostics.SimProfiler.Phase.Movement, t);
        ResolveCollisions();
        t = Mark(profiler, Diagnostics.SimProfiler.Phase.Collisions, t);
        BuildSpatialIndex(); // positions are fixed through weapons and projectiles
        foreach (var unit in _units)
            UpdateWeapons(unit);
        t = Mark(profiler, Diagnostics.SimProfiler.Phase.Weapons, t);
        UpdateProjectiles();
        _spatialValid = false;
        t = Mark(profiler, Diagnostics.SimProfiler.Phase.Projectiles, t);
        UpdateCombatStatus();
        UpdateSupport(); // timed with the combat status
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
        t = Mark(profiler, Diagnostics.SimProfiler.Phase.Production, t);
        UpdateResearch();
        t = Mark(profiler, Diagnostics.SimProfiler.Phase.Research, t);
        UpdateTransport(); // boarding at landing zones, space port launches (SimWorld.Transport)
        RemoveDestroyed();
        t = Mark(profiler, Diagnostics.SimProfiler.Phase.Removal, t);
        UpdateVictory();
        Mark(profiler, Diagnostics.SimProfiler.Phase.Victory, t);

        Tick++;
    }

    /// <summary>Adds the time since <paramref name="start"/> to a phase when profiling (see <see cref="Profiler"/>).</summary>
    private static long Mark(Diagnostics.SimProfiler? profiler, Diagnostics.SimProfiler.Phase phase, long start) =>
        profiler?.Mark(phase, start) ?? 0;

    // ---------------------------------------------------------------- commands

    private void Apply(Command command)
    {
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
                }

                BeginFormingOrdered(); // a platoon stopped as a whole steps into shape around its leader
                break;

            case ProduceCommand or CancelProductionCommand or SetRallyPointCommand or BuildCommand or AssistBuildCommand or SellCommand:
                ApplyProduction(command);
                break;

            case ResearchCommand or CancelResearchCommand:
                ApplyResearch(command);
                break;

            case BuildWallCommand or BuildBridgeCommand or FlattenCommand or DigTrenchCommand:
                ApplyWorks(command);
                break;

            case RepairCommand or SetAutoRepairCommand or SupplyCommand or RequestSupplyCommand or FetchSupplyCommand:
                ApplySupport(command);
                break;

            case DigTunnelCommand dig:
                ApplyDig(dig);
                break;

            case AttackPointCommand attackPoint:
                ApplyAttackPoint(attackPoint);
                break;

            case CreatePlatoonCommand or AddToPlatoonCommand or RemoveFromPlatoonCommand or DisposePlatoonCommand or SetPlatoonFormationCommand
                or RotatePlatoonCommand or SetPlatoonTypeCommand or SetPlatoonMovementModeCommand or SetPlatoonLightsCommand or SetPlatoonWallsCommand:
                ApplyPlatoons(command);
                break;

            case TravelCommand or SpacePortCreditsCommand or ShipCreditsCommand or TransporterCreditsCommand or LaunchTransporterCommand
                or TransporterMoveCommand or TransporterUnloadCommand or TransporterMoneyCommand or CallTransporterCommand or ActivateLandingZoneCommand:
                ApplyTransport(command);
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
                }

                break;
        }
    }

    /// <summary>Sends a unit to attack a target (the attack order, also given to platoons by themselves, see SimWorld.PlatoonCombat).</summary>
    private void OrderAttack(Unit unit, Unit target)
    {
        if (!AreHostile(unit.Owner, target.Owner) || unit.Weapons.Count == 0)
            return;
        unit.AttackOrderTargetId = target.Id;
        // The order itself tells where the target is; out of sight the unit heads there (see UpdateMovement).
        unit.AttackLastSeen = target.Position.Cell;
        unit.ChasingLastSeen = false;
        unit.AttackMoving = false;
        unit.AutoHarvest = false;
        unit.Harvest = HarvestState.Idle;
        unit.Order = UnitOrder.Attack;
        unit.RepathCountdown = 0;
    }

    private List<Unit> OwnedUnits(int player, IReadOnlyList<int>? ids) =>
        (ids ?? []).Select(Find).Where(u => u is { IsAlive: true } && u.Owner == player && (_transporters.Count == 0 || !IsTransporterUnit(u.Id))) // the campaign's transporter takes only its own commands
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

    private void PlanPathCore(Unit unit, (int X, int Y) goal, int? layer, bool weighted)
    {
        unit.Path.Clear();
        var start = unit.Position.Cell;
        if (unit.Stats.Movement == MovementClass.Air)
        {
            // Aircraft fly straight over everything (a grid search would only bend the line into octile legs).
            if (Nav.InBounds(goal.X, goal.Y) && goal != start)
                unit.Path.Add(goal);
            unit.PathIndex = 0;
            return;
        }

        // Standing where it cannot move (inside a footprint, on a cliff): out to the nearest open cell first (SimWorld.Access).
        if (EscapeCell(unit) is { } escape)
        {
            unit.Path.Add(escape);
            start = escape;
        }

        if (!HasUnderground && unit.Layer == SurfaceLayer && (layer ?? SurfaceLayer) == SurfaceLayer)
            _pathfinder.FindPath(start, goal, unit.Stats.Movement, unit.Path, weighted ? PlatoonPathWeight : 100);
        else
            PlanLayeredPath(unit, goal, layer ?? unit.Layer, start);
        unit.PathIndex = 0;
    }

    // ---------------------------------------------------------------- movement

    private void UpdateMovement(Unit unit)
    {
        if (unit.IsStructure)
            return;
        if (UpdateLift(unit))
            return; // riding a tunnel entrance's lift
        if (unit.IsDisabled)
            return; // electronics knocked out (ion/electro hit)
        if (unit.PlatoonHoldTick == Tick)
            return; // a platoon member waiting for the one ahead of it (SimWorld.PlatoonMovement)
        if (unit.Order == UnitOrder.AttackPoint && UpdateAttackPointMovement(unit))
            return; // in range of the cell it shells (SimWorld.GroundFire)
        if (unit.Order == UnitOrder.Attack)
        {
            var target = Find(unit.AttackOrderTargetId);
            if (target is not { IsAlive: true })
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

                // Close in until the target is inside weapon range, re-planning as it moves (through tunnel entrances
                // when it is on the other layer).
                if (target.Layer == unit.Layer && InRange(unit, target, unit.Stats.MaxRange))
                {
                    unit.Path.Clear();
                    return;
                }

                if (--unit.RepathCountdown <= 0)
                {
                    PlanPath(unit, target.Position.Cell, target.Layer);
                    unit.RepathCountdown = RepathInterval;
                }
            }
        }

        if (unit.Path.Count == 0)
        {
            if (unit.Order == UnitOrder.Move)
                unit.Order = UnitOrder.Idle;
            if (unit.Order == UnitOrder.Idle)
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

        var waypoint = FixVec2.CellCenter(cx, cy);
        var direction = waypoint - unit.Position;
        var step = unit.Speed / TicksPerSecond;

        // Units pushed back by others (separation) can stall just short of their waypoint, or keep turning back towards
        // it as they are pushed around it. Progress is measured from tick to tick, pushes included: after a few ticks
        // without getting closer than before, close enough counts, so they never wait for ever.
        var distance = direction.Length;
        if (unit.ProgressCell != (cx, cy))
        {
            unit.ProgressCell = (cx, cy);
            unit.ProgressBest = Fix.MaxValue;
            unit.StuckTicks = 0;
        }

        if (distance < unit.ProgressBest - step / 4)
        {
            unit.ProgressBest = distance;
            unit.StuckTicks = 0;
        }
        else
        {
            unit.StuckTicks++;
        }

        var tolerance = unit.PathIndex == unit.Path.Count - 1 ? ArrivalTolerance : WaypointTolerance;
        if (unit.StuckTicks < StuckThreshold || distance > tolerance)
        {
            if (direction != FixVec2.Zero)
            {
                var desired = BinaryAngle.Atan2(direction.Y, direction.X);
                unit.Heading = BinaryAngle.TurnTowards(unit.Heading, desired, unit.TurnRate / TicksPerSecond);
                // Tracked/wheeled vehicles slow down while turning sharply instead of sliding sideways.
                if (System.Math.Abs(BinaryAngle.Delta(unit.Heading, desired)) > 8192)
                    return;
            }

            unit.Position = unit.Position.MoveTowards(waypoint, step, out var reached);
            if (!reached)
                return;
        }

        unit.StuckTicks = 0;

        unit.PathIndex++;
        if (unit.PathIndex >= unit.Path.Count)
        {
            unit.Path.Clear();
            unit.AttackMoving = false;
            if (unit.Order == UnitOrder.Move)
                unit.Order = UnitOrder.Idle;
        }
        else if (unit.Path[unit.PathIndex] == unit.Path[unit.PathIndex - 1])
        {
            BeginLift(unit); // the same cell twice: change layer at a tunnel entrance
        }
    }

    /// <summary>Ends an attack (target down or lost from sight): an attack-move continues to its destination, otherwise idle.</summary>
    private void EndAttack(Unit unit)
    {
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

    /// <summary>Idle armed units engage the nearest enemy they can see, moving into range if necessary.</summary>
    private void AutoEngage(Unit unit)
    {
        var attackMoving = unit.Order == UnitOrder.Move && unit.AttackMoving;
        if ((unit.Order != UnitOrder.Idle && !attackMoving) || unit.Weapons.Count == 0 || !unit.IsAlive || unit.IsStructure || unit.IsDisabled)
            return;
        if (OnlyEmptyAmmunition(unit))
            return; // nothing left to fire until supplied (SimWorld.Support)
        if (unit.PlatoonId != 0 && PlatoonDecidesTargets(unit))
            return; // its platoon looks for targets and chases them as a group (SimWorld.PlatoonCombat)

        var target = NearestEnemy(unit, unit.Stats.MaxRange + AcquisitionBonus);
        if (target == null || InRange(unit, target, unit.Stats.MaxRange) || !CanChase(unit, target))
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

        var target = SelectTarget(unit);
        unit.TargetId = target?.Id ?? 0;
        if (target != null && unit.Stats.Movement == MovementClass.Naval)
            BringGunsToBear(unit, target); // SimWorld.Naval

        for (var i = 0; i < unit.Weapons.Count; i++)
        {
            var weapon = unit.Weapons[i];
            var stats = weapon.Stats;
            if (weapon.Cooldown > 0)
                weapon.Cooldown--;
            RechargeWeapon(weapon);
            if (unit.IsDisabled)
                continue;
            if (unit.Order == UnitOrder.AttackPoint && stats.AreaRadius > Fix.Zero)
            {
                UpdateGroundWeapon(unit, i, weapon); // shells the ordered cell (SimWorld.GroundFire)
                continue;
            }

            // Aim: desired yaw relative to the mount centre, limited by the mount's traverse; idle turrets re-centre.
            var desiredRelative = 0;
            if (target != null)
            {
                var toTarget = target.Position - unit.Position;
                var absolute = BinaryAngle.Atan2(toTarget.Y, toTarget.X);
                desiredRelative = BinaryAngle.Delta(unit.Heading + stats.MountYaw, absolute);
                if (stats.YawHalfRange < 32768)
                    desiredRelative = System.Math.Clamp(desiredRelative, -stats.YawHalfRange, stats.YawHalfRange);
            }

            weapon.TurretYaw = BinaryAngle.TurnTowards(weapon.TurretYaw, desiredRelative, stats.TurnRate);

            if (target == null || !IsReady(weapon) || !InRange(unit, target, stats.Range) || (target.IsAirborne && !stats.CanTargetAir))
                continue;
            var absoluteAim = BinaryAngle.Atan2((target.Position - unit.Position).Y, (target.Position - unit.Position).X);
            if (System.Math.Abs(BinaryAngle.Delta(unit.Heading + stats.MountYaw + weapon.TurretYaw, absoluteAim)) > AimTolerance)
                continue;

            Fire(unit, i, weapon, target);
        }
    }

    /// <summary>
    /// The ordered target if any; otherwise keep the current target while in range, else the nearest enemy in range.
    /// Only targets the unit's side can see are engaged.
    /// </summary>
    private Unit? SelectTarget(Unit unit)
    {
        if (unit.AttackOrderTargetId != 0 && Find(unit.AttackOrderTargetId) is { IsAlive: true } ordered && ordered.Layer == unit.Layer &&
            IsVisibleTo(unit.Owner, ordered))
            return ordered;

        var range = unit.Stats.MaxRange;
        if (unit.PlatoonId != 0 && PlatoonFocus(unit) is { } focus && InRange(unit, focus, range))
            return focus; // every member that can reach the platoon's target fires at it
        if (unit.TargetId != 0 && Find(unit.TargetId) is { IsAlive: true } current && current.Layer == unit.Layer && InRange(unit, current, range) &&
            IsVisibleTo(unit.Owner, current))
            return current;

        return NearestEnemy(unit, range);
    }

    private static bool InRange(Unit unit, Unit target, Fix range) =>
        (target.Position - unit.Position).LengthSquared <= range * range;

    private void Fire(Unit unit, int index, WeaponState weapon, Unit target)
    {
        var stats = weapon.Stats;
        // Ammunition weapons use up rounds that only supply refills (SimWorld.Support); the old timed refill is a tuning option.
        var fired = stats.NeedsSupply && !Combat.AmmoFallback ? ConsumeRounds(weapon) : ConsumeShot(weapon);
        var (damage, homing) = AmmoFor(unit.Owner, stats);

        var projectile = new Projectile
        {
            Id = _nextId++, Owner = unit.Owner, ShooterId = unit.Id, TargetUnitId = target.Id, Weapon = stats, Target = target.Position, Layer = unit.Layer,
            Count = fired, Damage = damage, Homing = homing,
        };
        projectile.Position = unit.Position;
        _events.Add(new WeaponFired(Tick, unit.Id, index, projectile.Id, unit.Position, target.Position, unit.Layer));

        if (stats.ProjectileSpeed <= Fix.Zero)
            Impact(projectile);
        else
            _projectiles.Add(projectile);
    }

    private void UpdateProjectiles()
    {
        for (var i = 0; i < _projectiles.Count; i++)
        {
            var projectile = _projectiles[i];
            if (projectile.Homing && Find(projectile.TargetUnitId) is { IsAlive: true } followed && followed.Layer == projectile.Layer)
                projectile.Target = followed.Position;
            projectile.Position = projectile.Position.MoveTowards(projectile.Target, projectile.Weapon.ProjectileSpeed, out var reached);
            if (!reached)
                continue;
            Impact(projectile);
            _projectiles.RemoveAt(i--);
        }
    }

    private void Impact(Projectile projectile)
    {
        var stats = projectile.Weapon;
        _events.Add(new ProjectileImpact(Tick, projectile.Id, stats.Id, projectile.Target, projectile.Layer));

        if (stats.AreaRadius > Fix.Zero)
        {
            // Area hits fall off linearly with the distance from the impact point, as in the original (damage × (R − d) / R
            // within HitRange cells).
            var radiusSquared = stats.AreaRadius * stats.AreaRadius;
            foreach (var unit in _units)
            {
                if (!unit.IsAlive || unit.Layer != projectile.Layer || !AreHostile(projectile.Owner, unit.Owner))
                    continue;
                var offset = unit.Position - projectile.Target;
                if (offset.LengthSquared > radiusSquared)
                    continue;
                var dealt = (int)((long)projectile.Damage * (stats.AreaRadius - offset.Length).Raw / stats.AreaRadius.Raw);
                if (dealt > 0)
                    Damage(unit, stats, dealt, projectile.Count, projectile.ShooterId);
            }

            return;
        }

        // Direct hit: the target must still be within half a cell of the aim point (moving units can dodge slow shots).
        if (Find(projectile.TargetUnitId) is { IsAlive: true } target && target.Layer == projectile.Layer &&
            (target.Position - projectile.Target).LengthSquared <= Fix.Half * Fix.Half)
            Damage(target, stats, projectile.Damage, projectile.Count, projectile.ShooterId);
    }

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
            foreach (var (x, y) in unit.Footprint)
                NavFor(unit.Layer).Occupy(x, y, false);
            _byId.Remove(unit.Id);
            _units.RemoveAt(i--);
        }
    }

    // ---------------------------------------------------------------- helpers

    /// <summary>
    /// Goal cells for a group, one per unit in order: ships and hover units get cells they can stand on (water for
    /// ships), everything else ground cells as before (<see cref="FormationCells(int, int, int, int, MovementClass)"/>).
    /// </summary>
    private List<(int X, int Y)> FormationCells(int tx, int ty, IReadOnlyList<Unit> units, int layer)
    {
        static MovementClass ClassOf(Unit u) => u.Stats.Movement is MovementClass.Naval or MovementClass.Hover ? u.Stats.Movement : MovementClass.Ground;
        var goals = new List<(int X, int Y)>(units.Count);
        var cells = new Dictionary<MovementClass, (List<(int X, int Y)> Cells, int Next)>();
        foreach (var unit in units)
        {
            var movement = ClassOf(unit);
            if (!cells.TryGetValue(movement, out var entry))
                entry = (FormationCells(tx, ty, units.Count(u => ClassOf(u) == movement), layer, movement), 0);
            goals.Add(entry.Cells[entry.Next]);
            cells[movement] = (entry.Cells, entry.Next + 1);
        }

        return goals;
    }

    /// <summary>How far (cells) group goals spread around a target at most.</summary>
    private const int FormationRadius = 64;

    /// <summary>
    /// Distinct passable cells around a target on a layer, nearest first, so groups don't stack on one cell. "Nearest" is
    /// by way, not by air: rings of cells a unit can drive to from the target (8 neighbours, no corner cutting; each ring
    /// row by row), starting from the target or, when a unit cannot stand there, from the passable cells of the nearest
    /// ring around it. On open ground these are exactly the square rings around the target; next to a river, a cliff or
    /// a wall the group stays on the target's side instead of being sent round to the far one. Only when the target's
    /// area is too small for the group do the remaining units take the nearest cells by air (as close as they get).
    /// Targets off the map count from the nearest edge cell.
    /// </summary>
    private List<(int X, int Y)> FormationCells(int tx, int ty, int count, int layer, MovementClass movement)
    {
        var nav = NavFor(layer);
        tx = System.Math.Clamp(tx, 0, nav.Width - 1);
        ty = System.Math.Clamp(ty, 0, nav.Height - 1);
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
                    if (System.Math.Max(System.Math.Abs(dx), System.Math.Abs(dy)) == radius && nav.IsPassable(tx + dx, ty + dy, movement))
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
                bool east = nav.IsPassable(x + 1, y, movement), west = nav.IsPassable(x - 1, y, movement);
                bool south = nav.IsPassable(x, y + 1, movement), north = nav.IsPassable(x, y - 1, movement);
                Visit(x + 1, y, east);
                Visit(x - 1, y, west);
                Visit(x, y + 1, south);
                Visit(x, y - 1, north);
                Visit(x + 1, y + 1, east && south && nav.IsPassable(x + 1, y + 1, movement));
                Visit(x - 1, y + 1, west && south && nav.IsPassable(x - 1, y + 1, movement));
                Visit(x + 1, y - 1, east && north && nav.IsPassable(x + 1, y - 1, movement));
                Visit(x - 1, y - 1, west && north && nav.IsPassable(x - 1, y - 1, movement));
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
                    if (System.Math.Max(System.Math.Abs(dx), System.Math.Abs(dy)) == radius && nav.IsPassable(tx + dx, ty + dy, movement) &&
                        taken!.Add((tx + dx, ty + dy)))
                        cells.Add((tx + dx, ty + dy));
                }
            }
        }

        while (cells.Count < count)
            cells.Add((tx, ty));
        return cells;

        void Visit(int x, int y, bool passable)
        {
            if (passable && seen.Add((x, y)))
                next.Add((x, y));
        }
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
            if (unit.Order == UnitOrder.AttackPoint)
            {
                Mix(unit.AttackPoint.X); // only a unit that shells a cell has one (hashes of games without ground fire stay as they were)
                Mix(unit.AttackPoint.Y);
                Mix(unit.AttackPointLayer);
            }

            Mix(unit.PathIndex);
            Mix(unit.TargetId);
            Mix(unit.Containers);
            Mix(unit.UnderConstruction ? 1 : 0);
            Mix(unit.BuildProgress.Raw);
            Mix(unit.ProductionProgress.Raw);
            Mix(unit.QueueInternal.Count);
            Mix(unit.WorkProgress.Raw);
            Mix((int)unit.Harvest);
            foreach (var weapon in unit.Weapons)
            {
                Mix(weapon.TurretYaw);
                Mix(weapon.Cooldown);
                Mix(weapon.Ammo);
                Mix(weapon.RechargeTicks);
            }
        }

        Mix(Resources.Hash());
        Mix(WorksHash());
        Mix(UndergroundHash());
        Mix(SupportHash());
        if (TransportHash() is var transport and not 0)
            Mix(transport); // only games with several worlds have transport state (single-world hashes stay as they were)
        if (PlatoonHash() is var platoons and not 0)
            Mix(platoons); // likewise only games that made a platoon
        foreach (var player in _players.Values.OrderBy(p => p.Id))
        {
            Mix(player.Id);
            Mix(player.Money);
            Mix(player.Research.Progress.Raw);
            Mix(player.Research.Completed.Count);
            Mix(player.Research.Queue.Count);
        }

        foreach (var projectile in _projectiles)
        {
            Mix(projectile.Id);
            Mix(projectile.Position.X.Raw);
            Mix(projectile.Position.Y.Raw);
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
