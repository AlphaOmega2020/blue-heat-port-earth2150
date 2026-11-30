using Earth2150.Simulation.Combat;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Units;

namespace Earth2150.Simulation;

/// <summary>
/// Shots: how each missile type flies and hits, after the original (docs/formats/PAR.md "Projectile flight"; Earth2150.exe
/// 0x49BDA0 picks a missile's tick by its Type). Bullets and shells hit in the firing tick; beams (lasers, electro bolts)
/// deal their damage in parts while they last; rockets, grenades, ion and plasma balls fly at their Speed (position units,
/// 1/256 cell, per tick) and meet whatever they reach first: the ground, a unit's or building's roof (units raise the
/// surface of the cells they hold, 0x4B21D0), an aircraft within half a cell; they pass through their own side's units
/// but not allies'. A shot that misses flies on until its lifetime ends (0x45C430) and explodes there. Artillery climbs,
/// waits hidden and dives (<see cref="BallisticPath"/>), bombs fall, sonic waves start at the barrel. Every area hit is a
/// wave a quarter cell wider each tick (0x49E220) that strikes friend and foe (sonic spares its side and aircraft, bombs
/// aircraft). Weapons with <see cref="ShotFlight.Legacy"/> (hand-made weapons, snapshots before version 9) keep the
/// port's earlier straight flight with a hit within half a cell.
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>Phase of a shot that has burst: its area wave spreads (<see cref="Projectile.Position"/> is the centre).</summary>
    private const byte WavePhase = 255;

    /// <summary>The phase of a shot whose area wave spreads (presentation does not draw it as a missile).</summary>
    public const byte WavePhaseOfShots = WavePhase;

    /// <summary>
    /// The most ticks a shot may have left (20 minutes), at its launch and when restored: a malformed snapshot cannot keep one in
    /// the air for ever, and a live shot never has more than the same shot restored.
    /// </summary>
    private const int MaxShotTicks = 20 * 60 * TicksPerSecond;

    /// <summary>The longest guidance interval (RocketType Guided50: 8 ticks; Guided75 4, Guided100 1, 0 unguided; 0x49F280).</summary>
    private const int MaxGuidanceTicks = 8;

    /// <summary>Rocket phases (0x4A20D0): turning onto the aim, on the line to it, past it.</summary>
    private const byte RocketTurning = 0, RocketOnLine = 1, RocketPast = 2;

    /// <summary>A beam deals a part on its first tick and then every 5 ticks (0x49E570).</summary>
    private const int BeamPartTicks = 5;

    /// <summary>Closer than this above the surface, a shot is tested every tick (0x4A3020 returns 1 under 96 units).</summary>
    private static readonly Fix NearSurface = Fix.FromRatio(96, 256);

    /// <summary>A wave widens by 64 position units a tick (0x49E220).</summary>
    private static readonly Fix WaveStep = Fix.FromRatio(1, 4);

    /// <summary>A body top assumed where the mesh gives none.</summary>
    private static readonly Fix DefaultBodyTop = Fix.FromRatio(1, 4);

    /// <summary>Lowest pitch of a falling shot: straight down (−64 of 256 steps).</summary>
    private const int StraightDown = -16384;

    // ---------------------------------------------------------------- heights

    /// <summary>
    /// Height above sea level of where a unit is, in cells: an aircraft in flight at (band − 1) quarter cells over the
    /// ground (Earth2150.exe 0x4AE810 and 0x4B1B70: z = ground + 64 × (band − 1)), an LC building in delivery at the base
    /// of its hanging or falling hull (<see cref="DeliveryFlight.BuildingHeight"/>, above sea level), anything else on the surface.
    /// </summary>
    public Fix HeightOf(Unit unit)
    {
        if (unit.InDelivery)
            return DeliveryHeightOf(unit);
        var ground = SurfaceHeight(unit.Position, unit.Layer);
        return unit.IsAirborne ? ground + Fix.FromRatio(System.Math.Max(unit.AirBand - 1, 0), 4) : ground;
    }

    /// <summary>
    /// The height of a building in delivery: its flight's building height (8.8 units above sea level, like the terrain's),
    /// else the surface (a hull with no flight). A plain loop over the few deliveries under way: no allocation in the tick.
    /// </summary>
    private Fix DeliveryHeightOf(Unit hull)
    {
        for (var i = 0; i < _deliveryFlights.Count; i++)
        {
            if (_deliveryFlights[i].BuildingId == hull.Id)
                return Fix.FromRatio(_deliveryFlights[i].BuildingHeight, 256);
        }

        return SurfaceHeight(hull.Position, hull.Layer);
    }

    /// <summary>The top of a unit's or building's body above the ground (cells).</summary>
    private static Fix RoofOf(Unit unit) => unit.Stats.BodyTop > Fix.Zero ? unit.Stats.BodyTop : DefaultBodyTop;

    // ---------------------------------------------------------------- buildings by cell

    private readonly int[]?[] _structureCells = new int[]?[2];
    private readonly List<int>[] _structureCellsUsed = [[], []];

    /// <summary>
    /// Which building stands on each cell (for the point test and the line of fire), rebuilt with the spatial index once a
    /// tick before the weapons: buildings do not move, but appear, go and change hands.
    /// </summary>
    private void StampStructureCells()
    {
        for (var layer = 0; layer < 2; layer++)
        {
            var nav = NavFor(layer);
            var cells = _structureCells[layer];
            if (cells == null || cells.Length != nav.Width * nav.Height)
            {
                cells = _structureCells[layer] = new int[nav.Width * nav.Height];
                _structureCellsUsed[layer].Clear();
            }

            foreach (var index in _structureCellsUsed[layer])
                cells[index] = 0;
            _structureCellsUsed[layer].Clear();
        }

        foreach (var unit in _units)
        {
            if (!unit.IsAlive || !unit.IsStructure || unit.InDelivery || (uint)unit.Layer > 1)
                continue;
            var nav = NavFor(unit.Layer);
            var cells = _structureCells[unit.Layer]!; // allocated above for both layers
            var footprint = unit.Footprint;
            for (var i = 0; i < footprint.Count; i++)
            {
                var (x, y) = footprint[i];
                if (!nav.InBounds(x, y))
                    continue;
                var index = y * nav.Width + x;
                if (cells[index] == 0)
                    _structureCellsUsed[unit.Layer].Add(index);
                cells[index] = unit.Id;
            }
        }
    }

    private Unit? StructureAt(int layer, int x, int y)
    {
        if ((uint)layer > 1 || _structureCells[layer] is not { } cells)
            return null;
        var nav = NavFor(layer);
        return nav.InBounds(x, y) && cells.Length == nav.Width * nav.Height && cells[y * nav.Width + x] is var id and not 0 &&
               Find(id) is { IsAlive: true } building ? building : null;
    }

    /// <summary>The building on a cell, else the ground unit holding it (not <paramref name="ignoreId"/>), and the roof over the cell.</summary>
    private Unit? HolderOf(int layer, int x, int y, Fix ground, int ignoreId, out Fix roof)
    {
        roof = ground;
        Unit? holder = StructureAt(layer, x, y);
        if (holder == null && UnitAt(layer, x, y) is var id and not 0 && Find(id) is { IsAlive: true, IsAirborne: false } unit)
            holder = unit;
        if (holder == null || holder.Id == ignoreId)
            return null;
        roof = ground + RoofOf(holder);
        return holder;
    }

    // ---------------------------------------------------------------- the point test

    private enum PointHit : byte { Clear, Near, Below, Air, OffMap }

    /// <summary>
    /// The original's point test (0x4A3020) for a shot at a point in space: below the surface of its cell (the ground, or
    /// the roof of the building or ground unit holding the cell) it meets that object (null: the bare ground); above it,
    /// an aircraft within half a cell on each axis. <paramref name="ignoreId"/> (the shooter) is never met.
    /// </summary>
    private PointHit TestPoint(FixVec2 point, Fix height, int layer, int ignoreId, out Unit? hit)
    {
        hit = null;
        var nav = NavFor(layer);
        var (x, y) = point.Cell;
        if (!nav.InBounds(x, y))
            return PointHit.OffMap;
        var ground = SurfaceHeight(point, layer);
        var holder = HolderOf(layer, x, y, ground, ignoreId, out var roof);
        if (height < roof)
        {
            hit = holder;
            return PointHit.Below;
        }

        if (AircraftAt(point, height, layer, ignoreId) is { } aircraft)
        {
            hit = aircraft;
            return PointHit.Air;
        }

        return height - roof < NearSurface ? PointHit.Near : PointHit.Clear;
    }

    /// <summary>
    /// An aircraft in flight within half a cell of a point on each axis, or null: the lowest id among them (the spatial
    /// buckets around the point, or every unit when the index is not valid). An LC building hanging in its delivery counts as
    /// one, at the base of its hull (<see cref="HeightOf"/>): the original treats it as airborne.
    /// </summary>
    private Unit? AircraftAt(FixVec2 point, Fix height, int layer, int ignoreId)
    {
        Unit? best = null;
        if (!_spatialValid || _spatialBuckets == null || (uint)layer > 1)
        {
            for (var i = 0; i < _units.Count; i++)
                best = CloserAircraft(best, _units[i], point, height, layer, ignoreId);
            return best;
        }

        var column = SpatialColumn(point.X.FloorToInt());
        var row = SpatialRow(point.Y.FloorToInt());
        for (var r = System.Math.Max(row - 1, 0); r <= System.Math.Min(row + 1, _spatialHeight - 1); r++)
        {
            for (var c = System.Math.Max(column - 1, 0); c <= System.Math.Min(column + 1, _spatialWidth - 1); c++)
            {
                var bucket = _spatialBuckets[SpatialBucket(layer, c, r)];
                for (var i = 0; i < bucket.Count; i++)
                    best = CloserAircraft(best, bucket[i], point, height, layer, ignoreId);
            }
        }

        return best;
    }

    private Unit? CloserAircraft(Unit? best, Unit unit, FixVec2 point, Fix height, int layer, int ignoreId)
    {
        if (unit.Id == ignoreId || unit.Layer != layer || !unit.IsAlive || !unit.IsAirborne || (best != null && best.Id < unit.Id))
            return best;
        var inside = Fix.FromRaw(System.Math.Abs((unit.Position.X - point.X).Raw)) < Fix.Half &&
                     Fix.FromRaw(System.Math.Abs((unit.Position.Y - point.Y).Raw)) < Fix.Half &&
                     Fix.FromRaw(System.Math.Abs((HeightOf(unit) - height).Raw)) < Fix.Half;
        return inside ? unit : best;
    }

    // ---------------------------------------------------------------- firing

    /// <summary>
    /// A weapon fires at a unit (the target, or the enemy that stands first in the line of fire, see <see cref="FirstInLine"/>);
    /// <paramref name="aimTargetId"/> is the unit the turret is aimed at (the target the shot was redirected from).
    /// </summary>
    private void Fire(Unit unit, int index, WeaponState weapon, Unit target, FixVec2 aim, Fix aimHeight, int aimTargetId)
    {
        var stats = weapon.Stats;
        // Ammunition weapons use up rounds that only supply refills (SimWorld.Support); the old timed refill is a tuning option.
        var fired = stats.NeedsSupply && !Combat.AmmoFallback ? ConsumeRounds(weapon) : ConsumeShot(weapon);
        if (stats.NeedsSupply && !Combat.AmmoFallback && LacksSalvo(weapon))
            unit.Behaviour.AmmoRanOut = true; // the unit scripts' OnCannonNoAmmo (SimWorld.Behaviour): no salvo left (0x450BD1)
        var ammo = AmmoFor(unit.Owner, stats);
        // Experience: more damage per projectile, a shorter shoot delay (SimWorld.Experience).
        var damage = ExperiencedDamage(unit, ammo.Damage);
        if (unit.Bonus.ShootDelayPercent != 0 && weapon.Cooldown == stats.ShootDelay)
            weapon.Cooldown = ExperiencedDelay(unit, stats);
        WeaponPace.Fired(weapon, target.Id); // the wait for the next look, a beam held on what was fired at (Combat.WeaponPace)

        var id = _nextId++;
        _events.Add(new WeaponFired(Tick, unit.Id, index, id, unit.Position, aim, unit.Layer, target.Id, aimHeight));
        var aimAt = HeightOfAim(target, aim, aimHeight);
        Launch(unit, index, stats, ammo, damage, fired, id, target, aimTargetId, aim, aimAt, aimHeight);
    }

    /// <summary>A weapon fires at a ground point (the unit scripts' fire at point; SimWorld.Behaviour).</summary>
    private void FireAtGround(Unit unit, int index, WeaponState weapon, FixVec2 point)
    {
        var stats = weapon.Stats;
        var fired = stats.NeedsSupply && !Combat.AmmoFallback ? ConsumeRounds(weapon) : ConsumeShot(weapon);
        if (stats.NeedsSupply && !Combat.AmmoFallback && LacksSalvo(weapon))
            unit.Behaviour.AmmoRanOut = true;
        var ammo = AmmoFor(unit.Owner, stats);
        // Experience, as in Fire: more damage per projectile, a shorter shoot delay.
        var damage = ExperiencedDamage(unit, ammo.Damage);
        if (unit.Bonus.ShootDelayPercent != 0 && weapon.Cooldown == stats.ShootDelay)
            weapon.Cooldown = ExperiencedDelay(unit, stats);
        WeaponPace.Fired(weapon, 0); // a beam at a point has no target to lose
        var id = _nextId++;
        _events.Add(new WeaponFired(Tick, unit.Id, index, id, unit.Position, point, unit.Layer));
        // Rockets fired at a point always fly unguided (0x49CA20 sets RocketType 1 for types 6 and 9).
        Launch(unit, index, stats, ammo with { GuidanceTicks = 0 }, damage, fired, id, null, 0, point, SurfaceHeight(point, unit.Layer), Fix.Zero);
    }

    /// <summary>
    /// Height above sea level of a shot's aim point: an aircraft's height (a building in delivery: its hull's), else the
    /// surface there, plus the marker.
    /// </summary>
    private Fix HeightOfAim(Unit target, FixVec2 aim, Fix aimHeight) =>
        (target.IsAirborne ? HeightOf(target) : SurfaceHeight(aim, target.Layer)) + aimHeight;

    private void Launch(Unit unit, int index, WeaponStats stats, Ammunition ammo, int damage, int fired, int id, Unit? target, int aimTargetId,
        FixVec2 aim, Fix aimAt, Fix aimHeight)
    {
        var barrel = unit.Position;
        var barrelAt = HeightOf(unit) + stats.MountHeight;
        var projectile = NewProjectile(unit, index, stats, ammo, damage, fired, id, target, aimTargetId, aim, aimAt, aimHeight, barrel, barrelAt);
        switch (stats.Flight)
        {
            case ShotFlight.Legacy:
                if (stats.ProjectileSpeed <= Fix.Zero)
                    LegacyImpact(projectile);
                else
                    _projectiles.Add(projectile);
                return;

            case ShotFlight.Instant:
                // Bullets and shells hit in the firing tick (0x49CD8A → 0x49D6C0): the unit fired at, or at a point the first
                // object the line to it passes under (as FirstInLine), else the ground there. Every area hit is a wave (PAR.md): ammunition
                // with a radius (mod data) starts its wave at that point instead, and the shot stays in the list as the wave.
                var area = ammo.AreaRadius > Fix.Zero;
                if (target != null)
                {
                    if (area)
                        StartWave(projectile, aim, aimAt);
                    else
                        DirectHit(projectile, target, aim, aimHeight);
                }
                else if (!unit.IsAirborne && FirstInLine(unit, stats, null, aim, TraceStart(unit, stats), aimAt) is { } first)
                {
                    var (struckAt, struckHeight) = AimPointOf(unit.Position, first); // where the object first in the line is struck, not the ground point beyond it
                    if (area)
                        StartWave(projectile, struckAt, HeightOfAim(first, struckAt, struckHeight));
                    else
                        DirectHit(projectile, first, struckAt, struckHeight);
                }
                else if (area)
                    StartWave(projectile, aim, aimAt);
                else
                    GroundHit(projectile, aim, aimAt);
                if (area)
                    _projectiles.Add(projectile);
                return;

            case ShotFlight.Beam:
                if (target == null)
                {
                    // At a point: the whole damage at once (0x49CA20 cases 1-3), as an instant shot: to the first object the line to the
                    // point passes under (the point may lie behind a hill, when PointInReach let the shot go for a unit standing before
                    // it), else the ground hit (the cell's object within half a cell of its position).
                    if (!unit.IsAirborne && FirstInLine(unit, stats, null, aim, TraceStart(unit, stats), aimAt) is { } first)
                    {
                        var (struckAt, struckHeight) = AimPointOf(unit.Position, first);
                        DirectHit(projectile, first, struckAt, struckHeight);
                    }
                    else
                        GroundHit(projectile, aim, aimAt);
                    return;
                }

                projectile.TicksLeft = System.Math.Clamp(stats.BeamTicks, 1, MaxShotTicks); // capped as a restored beam is
                _projectiles.Add(projectile);
                return;

            case ShotFlight.Sonic:
                // Lifetime 1: an area hit around the barrel (0x4A1010).
                StartWave(projectile, barrel, HeightOf(unit));
                _projectiles.Add(projectile);
                return;
        }

        _projectiles.Add(projectile);
    }

    private Projectile NewProjectile(Unit unit, int index, WeaponStats stats, Ammunition ammo, int damage, int fired, int id, Unit? target,
        int aimTargetId, FixVec2 aim, Fix aimAt, Fix aimHeight, FixVec2 barrel, Fix barrelAt)
    {
        var speed = Fix.FromRatio(System.Math.Max(stats.MissileSpeed, 1), 256);
        var flight = stats.Flight;
        var projectile = new Projectile
        {
            Id = id, Owner = unit.Owner, ShooterId = unit.Id, WeaponIndex = index, TargetUnitId = target?.Id ?? 0, AimTargetId = aimTargetId,
            Weapon = stats, Flight = flight, Target = aim, TargetHeight = aimAt, Position = barrel, Height = barrelAt, Layer = unit.Layer, Count = fired,
            Damage = damage, AreaRadius = ammo.AreaRadius, Homing = flight == ShotFlight.Legacy && ammo.Homing && target != null,
            AimHeight = aimHeight, ShooterType = unit.TypeId, GuidanceTicks = flight == ShotFlight.Rocket ? System.Math.Clamp(ammo.GuidanceTicks, 0, MaxGuidanceTicks) : 0,
            Origin = barrel, OriginHeight = barrelAt,
        };
        if (flight is ShotFlight.Legacy or ShotFlight.Instant or ShotFlight.Beam or ShotFlight.Sonic)
            return projectile;

        // The lifetime (0x49BEA0): r = range + experience + PlusRangeOfFire, × 1.5 for rockets and grenades; (r × 256 × 4/3) / Speed.
        var reach = RangeOf(unit, stats);
        if (flight is ShotFlight.Rocket or ShotFlight.Grenade)
            reach = reach * 3 / 2;
        // Capped as a restored shot is (MaxShotTicks): rule data with a huge range and Speed 1 would otherwise give a live shot
        // more ticks than the same shot after a snapshot, and a save would change the game.
        projectile.TicksLeft = System.Math.Clamp((reach * 4 / 3 / speed).FloorToInt(), 1, MaxShotTicks);

        var ground = aim - barrel;
        var distance = ground.Length;
        var flightTicks = System.Math.Max((OctagonalDistance(ground.X, ground.Y, aimAt - barrelAt) / speed).FloorToInt(), 1);
        switch (flight)
        {
            case ShotFlight.Straight:
                // A straight line in space at constant velocity (0x4A1A00, 0x4A1710).
                projectile.Velocity = new FixVec2(ground.X / flightTicks, ground.Y / flightTicks);
                projectile.VelocityUp = (aimAt - barrelAt) / flightTicks;
                break;

            case ShotFlight.Grenade:
            {
                // Straight at the aim on the ground; the pitch starts at the barrel's (BarrelBetaAngle) and falls by
                // 2 × (start − aim pitch) / flight time a tick, down to straight down (0x4A27C0, 0x4A0490).
                projectile.Velocity = new FixVec2(ground.X / flightTicks, ground.Y / flightTicks);
                var start = (sbyte)(stats.BarrelPitch & 0xFF) << 8;
                var aimPitch = SignedAngle(BinaryAngle.Atan2(aimAt - barrelAt, distance));
                projectile.Pitch = start;
                projectile.PitchStep = 2 * (start - aimPitch) / flightTicks;
                break;
            }

            case ShotFlight.Rocket:
                // Along the barrel's heading and pitch at first (0x4A20D0; the pitch is the weapon's BarrelBetaAngle, 0 for the
                // shipped rocket launchers: the barrel's animated pitch is not modelled); guided rockets look at their target every
                // few ticks (0x49F280).
                projectile.Yaw = (unit.Heading + stats.MountYaw + unit.Weapons[index].TurretYaw) & 0xFFFF;
                projectile.Pitch = (sbyte)(stats.BarrelPitch & 0xFF) << 8;
                projectile.PhaseTicks = projectile.GuidanceTicks;
                break;

            case ShotFlight.Ballistic:
                projectile.Path = new BallisticPath(barrel, barrelAt, aim, SurfaceHeight(aim, unit.Layer), speed, stats.AmmoType == 7,
                    (sbyte)(stats.BarrelPitch & 0xFF) << 8);
                break;

            case ShotFlight.Bomb:
                projectile.VelocityUp = -speed;
                break;
        }

        return projectile;
    }

    /// <summary>A binary angle as a signed one (−32768 … 32767).</summary>
    private static int SignedAngle(int angle) => (short)(angle & 0xFFFF);

    // ---------------------------------------------------------------- flight

    private void UpdateProjectiles()
    {
        for (var i = 0; i < _projectiles.Count; i++)
        {
            var projectile = _projectiles[i];
            var keep = projectile.Phase == WavePhase ? UpdateWave(projectile) : projectile.Flight switch
            {
                ShotFlight.Beam => UpdateBeam(projectile),
                ShotFlight.Straight or ShotFlight.Grenade or ShotFlight.Rocket => UpdateFlying(projectile),
                ShotFlight.Ballistic => UpdateBallistic(projectile),
                ShotFlight.Bomb => UpdateBomb(projectile),
                _ => UpdateLegacy(projectile),
            };
            if (!keep)
            {
                ReturnStruck(projectile);
                _projectiles.RemoveAt(i--);
            }
        }
    }

    /// <summary>An emptied list for a wave's struck units, from the pool (a new one only while the pool is dry).</summary>
    private List<int> TakeStruck() => _struckPool.Count > 0 ? _struckPool.Pop() : [];

    /// <summary>Gives a wave's struck list back to the pool, emptied.</summary>
    private void ReturnStruck(Projectile projectile)
    {
        if (projectile.Struck is not { } struck)
            return;
        struck.Clear();
        _struckPool.Push(struck);
        projectile.Struck = null;
    }

    /// <summary>The port's earlier flight: straight to the aim point, homing shots following their target.</summary>
    private bool UpdateLegacy(Projectile projectile)
    {
        // Homing shots follow a unit (buildings, aimed at a hit-target marker, do not move).
        if (projectile.Homing && Find(projectile.TargetUnitId) is { IsAlive: true, IsStructure: false } followed && followed.Layer == projectile.Layer)
            projectile.Target = followed.Position;
        projectile.Position = projectile.Position.MoveTowards(projectile.Target, projectile.Weapon.ProjectileSpeed, out var reached);
        if (!reached)
            return true;
        LegacyImpact(projectile);
        return false;
    }

    /// <summary>Rockets, grenades, ion and plasma balls: one step, then the point test where the original makes it.</summary>
    private bool UpdateFlying(Projectile projectile)
    {
        projectile.Age++;
        switch (projectile.Flight)
        {
            case ShotFlight.Rocket:
                SteerRocket(projectile);
                break;
            case ShotFlight.Grenade:
                projectile.Pitch = System.Math.Max(projectile.Pitch - projectile.PitchStep, StraightDown);
                projectile.VelocityUp = BinaryAngle.Sin(projectile.Pitch) * Fix.FromRatio(System.Math.Max(projectile.Weapon.MissileSpeed, 1), 256);
                break;
        }

        var from = projectile.Position;
        var fromHeight = projectile.Height;
        projectile.Position = from + projectile.Velocity;
        projectile.Height = fromHeight + projectile.VelocityUp;
        // A shot that has left the map is removed silently, also when its lifetime ends on that tick (a wave could reach units on the map).
        var (cellX, cellY) = projectile.Position.Cell;
        if (!NavFor(projectile.Layer).InBounds(cellX, cellY))
            return false;
        if (--projectile.TicksLeft <= 0)
            return Burst(projectile, projectile.Position, projectile.Height, null);

        // Tested when the step crosses a half-cell line on any axis, or every tick near the ground or objects (0x4A3020, +308).
        if (!projectile.Near && !CrossesHalfCell(from.X, projectile.Position.X) && !CrossesHalfCell(from.Y, projectile.Position.Y) &&
            !CrossesHalfCell(fromHeight, projectile.Height))
            return true;
        switch (TestPoint(projectile.Position, projectile.Height, projectile.Layer, projectile.ShooterId, out var hit))
        {
            case PointHit.OffMap:
                return false; // removed silently
            case PointHit.Clear:
                projectile.Near = false;
                return true;
            case PointHit.Near:
                projectile.Near = true;
                return true;
        }

        projectile.Near = true;
        // Through the shooter's own side's units, unless it was fired at one of them (0xC00101 against the shooter's player).
        if (hit != null && hit.Owner == projectile.Owner && hit.Id != projectile.TargetUnitId)
            return true;
        return Burst(projectile, projectile.Position, projectile.Height, hit);
    }

    private static bool CrossesHalfCell(Fix from, Fix to) => from.Raw >> (Fix.FractionBits - 1) != to.Raw >> (Fix.FractionBits - 1);

    /// <summary>
    /// A rocket's steering. Guided ones (0x49F280) turn towards their aim point at the turn rate every tick and take the
    /// target's aim point again every <see cref="Projectile.GuidanceTicks"/>; with the target gone they fly on to the last
    /// point. Unguided ones (0x4A20D0, 0x49E6C0) turn onto the aim, then fly a straight line on the ground with an arc in
    /// height, and past the aim fly on straight.
    /// </summary>
    private void SteerRocket(Projectile projectile)
    {
        var speed = Fix.FromRatio(System.Math.Max(projectile.Weapon.MissileSpeed, 1), 256);
        var turn = System.Math.Max(projectile.Weapon.MissileSpeed / 8, 1) << 8;
        if (projectile.GuidanceTicks > 0 && projectile.TargetUnitId != 0)
        {
            if (--projectile.PhaseTicks <= 0)
            {
                projectile.PhaseTicks = projectile.GuidanceTicks;
                if (Find(projectile.TargetUnitId) is { IsAlive: true } target && target.Layer == projectile.Layer)
                {
                    var (aim, aimHeight) = AimPointOf(projectile.Position, target);
                    projectile.Target = aim;
                    projectile.TargetHeight = HeightOfAim(target, aim, aimHeight);
                }
                else
                {
                    // Flies on unguided to the last point (PAR.md "Projectile flight"): it turns onto the aim, flies the line with its arc
                    // and past the aim straight on, instead of steering to the point and back again.
                    projectile.TargetUnitId = 0;
                    projectile.GuidanceTicks = 0;
                    projectile.Phase = RocketTurning;
                }
            }
        }

        var toAim = projectile.Target - projectile.Position;
        var wantYaw = BinaryAngle.Atan2(toAim.Y, toAim.X);
        if (projectile.GuidanceTicks > 0 || projectile.Phase == RocketTurning)
        {
            projectile.Yaw = BinaryAngle.TurnTowards(projectile.Yaw, wantYaw, turn);
            var ground = toAim.Length;
            var wantPitch = SignedAngle(BinaryAngle.Atan2(projectile.TargetHeight - projectile.Height, ground));
            if (projectile.GuidanceTicks > 0)
                projectile.Pitch = SignedAngle(BinaryAngle.TurnTowards(projectile.Pitch, wantPitch, turn));
            var horizontal = BinaryAngle.Cos(projectile.Pitch) * speed;
            projectile.Velocity = new FixVec2(BinaryAngle.Cos(projectile.Yaw) * horizontal, BinaryAngle.Sin(projectile.Yaw) * horizontal);
            projectile.VelocityUp = BinaryAngle.Sin(projectile.Pitch) * speed;
            if (projectile.GuidanceTicks > 0 || projectile.Yaw != wantYaw)
                return;

            // On the aim: a straight line on the ground, the pitch falling by 2 × (start − aim pitch) / time to the aim.
            projectile.Phase = RocketOnLine;
            var ticks = System.Math.Max((ground / Fix.Max(horizontal, Fix.FromRaw(1))).FloorToInt(), 1);
            projectile.Velocity = ground > Fix.Zero ? new FixVec2(toAim.X * horizontal / ground, toAim.Y * horizontal / ground) : FixVec2.Zero;
            projectile.Remaining = ground;
            projectile.PitchStep = System.Math.Abs(projectile.Pitch - wantPitch) <= 2 << 8 ? 0 : 2 * (projectile.Pitch - wantPitch) / ticks;
            return;
        }

        if (projectile.Phase == RocketOnLine)
        {
            projectile.Pitch = System.Math.Max(projectile.Pitch - System.Math.Clamp(projectile.PitchStep, -turn, turn), StraightDown);
            projectile.VelocityUp = BinaryAngle.Sin(projectile.Pitch) * speed;
            projectile.Remaining -= projectile.Velocity.Length;
            if (projectile.Remaining < Fix.Zero)
                projectile.Phase = RocketPast; // flies on as it goes
        }
    }

    /// <summary>
    /// Artillery: along its <see cref="BallisticPath"/>; it bursts at the end, or below the surface in its dive (the ground, or
    /// the roof of a building or unit standing on a cell) at its last point above the ground (docs/formats/PAR.md "Projectile
    /// flight"). No object meets it on the way otherwise. Port: a shell bursts under the roofs of buildings and ground units in
    /// its dive (units raise the cell heights the original's point test reads, 0x4B21D0), where super missiles test the plain ground.
    /// </summary>
    private bool UpdateBallistic(Projectile projectile)
    {
        var before = projectile.Position;
        var beforeHeight = projectile.Height;
        projectile.Age++;
        var (position, height) = projectile.Path.At(projectile.Age);
        projectile.Position = position;
        projectile.Height = height;
        // The below-surface test runs on the last tick too: ground raised at the aim since the launch takes the shell at its last
        // point above it. Otherwise the end bursts at the aim at the path's end height (the ground there at the launch).
        if (projectile.Path.IsDiving(projectile.Age) && IsBelowSurface(position, height, projectile.Layer, projectile.ShooterId))
            return Burst(projectile, before, beforeHeight, null);
        if (projectile.Age >= projectile.Path.Duration)
            return Burst(projectile, projectile.Target, projectile.Path.ToHeight, null);
        return true;
    }

    /// <summary>Whether a point in space lies under the surface of its cell: the ground, or the roof of the building or ground unit holding the cell (not <paramref name="ignoreId"/>).</summary>
    private bool IsBelowSurface(FixVec2 point, Fix height, int layer, int ignoreId)
    {
        var (x, y) = point.Cell;
        if (!NavFor(layer).InBounds(x, y))
            return false;
        HolderOf(layer, x, y, SurfaceHeight(point, layer), ignoreId, out var roof);
        return height < roof;
    }

    /// <summary>Bombs fall straight down at their Speed and burst below the surface (0x4A13E0).</summary>
    private bool UpdateBomb(Projectile projectile)
    {
        projectile.Age++;
        projectile.Height += projectile.VelocityUp;
        var test = TestPoint(projectile.Position, projectile.Height, projectile.Layer, projectile.ShooterId, out var hit);
        if (test == PointHit.OffMap)
            return false;
        return test != PointHit.Below || Burst(projectile, projectile.Position, projectile.Height, hit);
    }

    // ---------------------------------------------------------------- beams

    /// <summary>
    /// A beam (0x49E570): a part of Damage / (TimeOfShoot / 4) on its first tick and then every 5 ticks while less than the
    /// damage is dealt, the rest at the end if the target lives. It ends when the target dies, and breaks off with the rest
    /// lost when the target is more than half a cell beyond range or the weapon no longer aims at it (also when the shooter takes
    /// another target), or when its shooter
    /// is gone, disabled, without power or no longer carries the weapon (0x49E670). The line of fire is not traced again.
    /// </summary>
    private bool UpdateBeam(Projectile projectile)
    {
        projectile.Age++;
        if (Find(projectile.TargetUnitId) is not { IsAlive: true } target)
        {
            // The target is down: the beam goes out. The weapon holding it is not marked: it finds the target dead in its own next
            // tick (BeamTargetGone), whichever projectile or unit killed it, so the delay does not depend on the projectile order.
            _events.Add(new BeamEnded(Tick, projectile.Id));
            return false;
        }

        if (BeamBroken(projectile, target))
        {
            _events.Add(new BeamEnded(Tick, projectile.Id));
            CutBeamHold(projectile);
            return false;
        }

        var stats = projectile.Weapon;
        var part = stats.BeamTicks > 4 ? projectile.Damage / (stats.BeamTicks / 4) : projectile.Damage;
        if ((projectile.Age - 1) % BeamPartTicks == 0 && projectile.Dealt < projectile.Damage)
        {
            var amount = System.Math.Min(System.Math.Max(part, 1), projectile.Damage - projectile.Dealt);
            if (projectile.Dealt == 0)
                _events.Add(new ProjectileImpact(Tick, projectile.Id, stats.Id, projectile.Target, projectile.Layer, target.Id, projectile.AimHeight));
            projectile.Dealt += amount;
            Damage(target, stats, amount, projectile.Count, projectile.ShooterId);
        }

        if (--projectile.TicksLeft > 0)
            return true;
        var rest = projectile.Damage - projectile.Dealt;
        if (rest > 0 && target.IsAlive)
            Damage(target, stats, rest, projectile.Count, projectile.ShooterId);
        _events.Add(new BeamEnded(Tick, projectile.Id));
        return false;
    }

    /// <summary>
    /// A beam breaks off before its end (range, aim, shooter; a dead target is found by the weapon itself): the weapon that holds it
    /// is told (<see cref="WeaponState.BeamTargetId"/> <see cref="WeaponPace.BeamCutLate"/>), and breaks its hold off on its
    /// next tick (Combat.WeaponPace.StepBeam). In the original the held beam's state checks the range and the turret's aim in the
    /// weapon's own tick (0x4505B9-0x4505CB, 0x450609) and ends the hold through 0x4509CE; the port's weapons update before the
    /// projectiles, so it sees the cut one tick later. Only the weapon still holding this shot is marked.
    /// </summary>
    private void CutBeamHold(Projectile projectile)
    {
        if (Find(projectile.ShooterId) is not { } shooter || projectile.WeaponIndex < 0 || projectile.WeaponIndex >= shooter.Weapons.Count)
            return;
        var weapon = shooter.Weapons[projectile.WeaponIndex];
        // The weapon of the shot by its id as well: a refit may have put another one on this index (Refit cuts the holds it keeps).
        if (weapon.Stats.Id == projectile.Weapon.Id && weapon.BeamHold > 0 && weapon.BeamTargetId > 0 && weapon.BeamTargetId == projectile.TargetUnitId)
            weapon.BeamTargetId = WeaponPace.BeamCutLate;
    }

    private bool BeamBroken(Projectile projectile, Unit target)
    {
        if (Find(projectile.ShooterId) is not { IsAlive: true } shooter || shooter.IsDisabled || !shooter.HasPower ||
            projectile.WeaponIndex < 0 || projectile.WeaponIndex >= shooter.Weapons.Count)
            return true;
        var weapon = shooter.Weapons[projectile.WeaponIndex];
        // The weapon is the one the shot was fired from: by the shooter's type and the weapon's id (both saved), not by object,
        // since a refit gives the unit new stats objects and a restored world has only the saved values to compare. In a live world
        // a refit ends the shooter's beams itself (EndBeamsOf), so the type check matters only for a beam restored from an older
        // save, whose shooter has been refitted since it was saved.
        if (shooter.TypeId != projectile.ShooterType || weapon.Stats.Id != projectile.Weapon.Id || target.Layer != shooter.Layer)
            return true;
        var (aim, aimHeight) = AimPointOf(shooter.Position, target);
        if (WeaponDistance(shooter, weapon.Stats, target, aim, aimHeight) > RangeOf(shooter, weapon.Stats) + Fix.Half)
            return true;
        // The beam follows its own target (the enemy that took the shot in the line, when it took one over) and ends when that one
        // dies. It breaks when the shooter takes a target that is neither that one nor the unit the turret was aimed at when it fired.
        // No target at all (TargetId 0: just past the nominal range, a unit moved into the line, a tick without sight, the unit aimed
        // at is gone) is no other target: the line is not traced again during the beam, and only the half-cell margin above and the
        // turret's aim below decide (PAR.md, "Beams"). An idle turret re-centres, so a target off the mount's centre may fail the aim
        // check after a few ticks of that.
        if (shooter.TargetId != 0 && shooter.TargetId != projectile.AimTargetId && shooter.TargetId != projectile.TargetUnitId)
            return true;
        // The turret points at the unit it was aimed at while that one lives on the shooter's layer, unless the shooter now targets the
        // beam's own target; otherwise at the beam's target.
        var pointedAt = aim;
        if (projectile.AimTargetId != target.Id && shooter.TargetId != target.Id && Find(projectile.AimTargetId) is { IsAlive: true } pointed &&
            pointed.Layer == shooter.Layer)
            pointedAt = AimPointOf(shooter.Position, pointed).Point;

        var toAim = pointedAt - shooter.Position;
        var absolute = BinaryAngle.Atan2(toAim.Y, toAim.X);
        return System.Math.Abs(BinaryAngle.Delta(shooter.Heading + weapon.Stats.MountYaw + weapon.TurretYaw, absolute)) > AimTolerance;
    }

    // ---------------------------------------------------------------- hits

    /// <summary>
    /// A shot meets something or its time runs out: an area missile starts its wave there; a direct one hits the object it
    /// met with its full damage (0x49D6C0), or the ground there (<see cref="GroundHit"/>). Returns whether it stays (a wave).
    /// </summary>
    private bool Burst(Projectile projectile, FixVec2 at, Fix height, Unit? hit)
    {
        if (projectile.AreaRadius > Fix.Zero)
        {
            StartWave(projectile, at, height);
            return true;
        }

        if (hit != null)
            DirectHit(projectile, hit, at, height - SurfaceHeight(at, projectile.Layer));
        else
            GroundHit(projectile, at, height);
        return false;
    }

    private void DirectHit(Projectile projectile, Unit hit, FixVec2 at, Fix aboveGround)
    {
        _events.Add(new ProjectileImpact(Tick, projectile.Id, projectile.Weapon.Id, at, projectile.Layer, hit.Id, aboveGround));
        Damage(hit, projectile.Weapon, projectile.Damage, projectile.Count, projectile.ShooterId);
    }

    /// <summary>
    /// A direct missile on the ground (0x49D8B0): the building on the cell, or the unit holding it, takes the full damage,
    /// whoever's it is, if its position is within half a cell (0x498770). A unit is measured in space; a building on the
    /// ground (octagonal, so a shot on a far footprint cell of a large building misses it) and, for the height, by its roof:
    /// a shot that ends more than half a cell above the roof (a lifetime that ran out high in the air) misses it.
    /// </summary>
    private void GroundHit(Projectile projectile, FixVec2 at, Fix height)
    {
        var (x, y) = at.Cell;
        var ground = SurfaceHeight(at, projectile.Layer);
        Unit? hit = StructureAt(projectile.Layer, x, y);
        if (hit != null && (height - (ground + RoofOf(hit)) > Fix.Half ||
                            OctagonalDistance(hit.Position.X - at.X, hit.Position.Y - at.Y) >= Fix.Half))
            hit = null;
        if (hit == null && UnitAt(projectile.Layer, x, y) is var id and not 0 && Find(id) is { IsAlive: true } unit &&
            OctagonalDistance(unit.Position.X - at.X, unit.Position.Y - at.Y, HeightOf(unit) - height) < Fix.Half)
            hit = unit;
        _events.Add(new ProjectileImpact(Tick, projectile.Id, projectile.Weapon.Id, at, projectile.Layer, hit?.Id ?? 0, Fix.Max(height - ground, Fix.Zero)));
        if (hit != null)
            Damage(hit, projectile.Weapon, projectile.Damage, projectile.Count, projectile.ShooterId);
    }

    /// <summary>Turns a shot into its area wave at a point (enemy mines in the blast go off at once, SimWorld.Mines).</summary>
    private void StartWave(Projectile projectile, FixVec2 at, Fix height)
    {
        projectile.Phase = WavePhase;
        projectile.Position = at;
        projectile.Height = height;
        projectile.Age = 0;
        projectile.TicksLeft = System.Math.Max((projectile.AreaRadius / WaveStep).FloorToInt(), 1);
        projectile.Struck = TakeStruck(); // once per wave; units are struck once as the edge passes them
        if (projectile.Flight != ShotFlight.Sonic)
            _events.Add(new ProjectileImpact(Tick, projectile.Id, projectile.Weapon.Id, at, projectile.Layer));
        HitMinesInArea(projectile.Owner, projectile.ShooterId, at, projectile.Layer, projectile.AreaRadius, projectile.Damage);
    }

    /// <summary>
    /// One tick of an area wave (0x49DA90, 0x49E220): its edge moves out a quarter cell, and everything the edge has reached
    /// takes damage × (R − d) / R once (the distance when the edge reaches it, whether it stands or moves). Friend and foe on
    /// its layer are struck, the shooter too; the distance is the octagonal one in
    /// space with the height difference counted twice. A sonic wave measures on the ground (largest + smallest / 2) and
    /// spares the shooter's side, its allies and aircraft; a bomb's spares aircraft.
    /// </summary>
    private bool UpdateWave(Projectile projectile)
    {
        projectile.Age++;
        var radius = projectile.AreaRadius;
        if (radius <= Fix.Zero)
            return false; // nothing to spread (a restored shot with no radius)
        var outer = WaveStep * projectile.Age;
        var struck = projectile.Struck ??= TakeStruck();
        var sonic = projectile.Flight == ShotFlight.Sonic;
        var bomb = projectile.Flight == ShotFlight.Bomb;
        var shooterOwner = Find(projectile.ShooterId)?.Owner ?? projectile.Owner;
        for (var i = 0; i < _units.Count; i++)
        {
            var unit = _units[i];
            if (!unit.IsAlive || unit.Layer != projectile.Layer)
                continue;
            if ((sonic || bomb) && unit.IsAirborne)
                continue;
            if (sonic && (unit.Id == projectile.ShooterId || unit.Owner == shooterOwner || AreAllied(shooterOwner, unit.Owner)))
                continue;
            var offset = unit.Position - projectile.Position;
            var d = sonic ? OctagonalDistance(offset.X, offset.Y) : OctagonalDistance(offset.X, offset.Y, (HeightOf(unit) - projectile.Height) * 2);
            if (d >= outer || d >= radius || struck.Contains(unit.Id))
                continue;
            struck.Add(unit.Id);
            var dealt = (int)((long)projectile.Damage * (radius - d).Raw / radius.Raw);
            if (dealt > 0)
                Damage(unit, projectile.Weapon, dealt, projectile.Count, projectile.ShooterId);
        }

        return --projectile.TicksLeft > 0;
    }

    /// <summary>The port's earlier hit of a legacy shot (see the class summary).</summary>
    private void LegacyImpact(Projectile projectile)
    {
        var stats = projectile.Weapon;
        if (stats.AreaRadius > Fix.Zero)
        {
            _events.Add(new ProjectileImpact(Tick, projectile.Id, stats.Id, projectile.Target, projectile.Layer));
            // Area hits fall off linearly with the distance from the impact point (damage × (R − d) / R within HitRange cells).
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

            // Enemy mines in the blast go off too (SimWorld.Mines).
            HitMinesInArea(projectile.Owner, projectile.ShooterId, projectile.Target, projectile.Layer, stats.AreaRadius, projectile.Damage);
            return;
        }

        // Direct hit: the target must still be within half a cell of the aim point (moving units can dodge slow shots;
        // buildings, aimed at a hit-target marker, cannot). A miss ends on the ground.
        if (Find(projectile.TargetUnitId) is { IsAlive: true } target && target.Layer == projectile.Layer &&
            (target.IsStructure || (target.Position - projectile.Target).LengthSquared <= Fix.Half * Fix.Half))
        {
            _events.Add(new ProjectileImpact(Tick, projectile.Id, stats.Id, projectile.Target, projectile.Layer, target.Id, projectile.AimHeight));
            Damage(target, stats, projectile.Damage, projectile.Count, projectile.ShooterId);
            return;
        }

        _events.Add(new ProjectileImpact(Tick, projectile.Id, stats.Id, projectile.Target, projectile.Layer));
    }
}
