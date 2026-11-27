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
    /// ground (Earth2150.exe 0x4AE810 and 0x4B1B70: z = ground + 64 × (band − 1)), anything else on the surface.
    /// </summary>
    public Fix HeightOf(Unit unit)
    {
        var ground = SurfaceHeight(unit.Position, unit.Layer);
        return unit.IsAirborne && !unit.InDelivery ? ground + Fix.FromRatio(System.Math.Max(unit.AirBand - 1, 0), 4) : ground;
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
            foreach (var (x, y) in unit.Footprint)
            {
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
        return nav.InBounds(x, y) && cells.Length == nav.Width * nav.Height && cells[y * nav.Width + x] is var id and not 0 ? Find(id) : null;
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
    /// buckets around the point, or every unit when the index is not valid).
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
        if (unit.Id == ignoreId || unit.Layer != layer || !unit.IsAlive || !unit.IsAirborne || unit.InDelivery || (best != null && best.Id < unit.Id))
            return best;
        var inside = Fix.FromRaw(System.Math.Abs((unit.Position.X - point.X).Raw)) < Fix.Half &&
                     Fix.FromRaw(System.Math.Abs((unit.Position.Y - point.Y).Raw)) < Fix.Half &&
                     Fix.FromRaw(System.Math.Abs((HeightOf(unit) - height).Raw)) < Fix.Half;
        return inside ? unit : best;
    }

    // ---------------------------------------------------------------- firing

    /// <summary>A weapon fires at a unit (the target, or the enemy that stands first in the line of fire, see <see cref="FirstInLine"/>).</summary>
    private void Fire(Unit unit, int index, WeaponState weapon, Unit target, FixVec2 aim, Fix aimHeight)
    {
        var stats = weapon.Stats;
        // Ammunition weapons use up rounds that only supply refills (SimWorld.Support); the old timed refill is a tuning option.
        var fired = stats.NeedsSupply && !Combat.AmmoFallback ? ConsumeRounds(weapon) : ConsumeShot(weapon);
        if (stats.NeedsSupply && !Combat.AmmoFallback && weapon.Ammo <= 0)
            unit.Behaviour.AmmoRanOut = true; // the unit scripts' OnCannonNoAmmo (SimWorld.Behaviour)
        var ammo = AmmoFor(unit.Owner, stats);
        // Experience: more damage per projectile, a shorter shoot delay (SimWorld.Experience).
        var damage = ExperiencedDamage(unit, ammo.Damage);
        if (unit.Bonus.ShootDelayPercent != 0 && weapon.Cooldown == stats.ShootDelay)
            weapon.Cooldown = ExperiencedDelay(unit, stats);

        var id = _nextId++;
        _events.Add(new WeaponFired(Tick, unit.Id, index, id, unit.Position, aim, unit.Layer, target.Id, aimHeight));
        var aimAt = HeightOfAim(target, aim, aimHeight);
        Launch(unit, index, stats, ammo, damage, fired, id, target, aim, aimAt, aimHeight);
    }

    /// <summary>A weapon fires at a ground point (the unit scripts' fire at point; SimWorld.Behaviour).</summary>
    private void FireAtGround(Unit unit, int index, WeaponState weapon, FixVec2 point)
    {
        var stats = weapon.Stats;
        var fired = stats.NeedsSupply && !Combat.AmmoFallback ? ConsumeRounds(weapon) : ConsumeShot(weapon);
        if (stats.NeedsSupply && weapon.Ammo <= 0)
            unit.Behaviour.AmmoRanOut = true;
        var ammo = AmmoFor(unit.Owner, stats);
        var id = _nextId++;
        _events.Add(new WeaponFired(Tick, unit.Id, index, id, unit.Position, point, unit.Layer));
        // Rockets fired at a point always fly unguided (0x49CA20 sets RocketType 1 for types 6 and 9).
        Launch(unit, index, stats, ammo with { GuidanceTicks = 0 }, ammo.Damage, fired, id, null, point, SurfaceHeight(point, unit.Layer), Fix.Zero);
    }

    /// <summary>Height above sea level of a shot's aim point: an aircraft's height, else the surface there, plus the marker.</summary>
    private Fix HeightOfAim(Unit target, FixVec2 aim, Fix aimHeight) =>
        (target.IsAirborne && !target.InDelivery ? HeightOf(target) : SurfaceHeight(aim, target.Layer)) + aimHeight;

    private void Launch(Unit unit, int index, WeaponStats stats, Ammunition ammo, int damage, int fired, int id, Unit? target, FixVec2 aim,
        Fix aimAt, Fix aimHeight)
    {
        var barrel = unit.Position;
        var barrelAt = HeightOf(unit) + stats.MountHeight;
        var projectile = NewProjectile(unit, index, stats, ammo, damage, fired, id, target, aim, aimAt, aimHeight, barrel, barrelAt);
        switch (stats.Flight)
        {
            case ShotFlight.Legacy:
                if (stats.ProjectileSpeed <= Fix.Zero)
                    LegacyImpact(projectile);
                else
                    _projectiles.Add(projectile);
                return;

            case ShotFlight.Instant:
                // Bullets and shells hit in the firing tick (0x49CD8A → 0x49D6C0): the unit fired at, or the ground at the point.
                if (target != null)
                    DirectHit(projectile, target, aim, aimHeight);
                else
                    GroundHit(projectile, aim, aimAt);
                return;

            case ShotFlight.Beam:
                if (target == null)
                {
                    // At a point: the whole damage at once to the cell's object (0x49CA20 cases 1-3).
                    GroundHit(projectile, aim, aimAt);
                    return;
                }

                projectile.TicksLeft = System.Math.Max(stats.BeamTicks, 1);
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
        FixVec2 aim, Fix aimAt, Fix aimHeight, FixVec2 barrel, Fix barrelAt)
    {
        var speed = Fix.FromRatio(System.Math.Max(stats.MissileSpeed, 1), 256);
        var flight = stats.Flight;
        var projectile = new Projectile
        {
            Id = id, Owner = unit.Owner, ShooterId = unit.Id, WeaponIndex = index, TargetUnitId = target?.Id ?? 0, Weapon = stats,
            Flight = flight, Target = aim, TargetHeight = aimAt, Position = barrel, Height = barrelAt, Layer = unit.Layer, Count = fired,
            Damage = damage, AreaRadius = ammo.AreaRadius, Homing = flight == ShotFlight.Legacy && ammo.Homing && target != null,
            AimHeight = aimHeight, ShooterType = unit.TypeId, GuidanceTicks = flight == ShotFlight.Rocket ? ammo.GuidanceTicks : 0,
            Origin = barrel, OriginHeight = barrelAt,
        };
        if (flight is ShotFlight.Legacy or ShotFlight.Instant or ShotFlight.Beam or ShotFlight.Sonic)
            return projectile;

        // The lifetime (0x49BEA0): r = range + experience + PlusRangeOfFire, × 1.5 for rockets and grenades; (r × 256 × 4/3) / Speed.
        var reach = RangeOf(unit, stats);
        if (flight is ShotFlight.Rocket or ShotFlight.Grenade)
            reach = reach * 3 / 2;
        projectile.TicksLeft = System.Math.Max((reach * 4 / 3 / speed).FloorToInt(), 1);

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
                // Along the barrel's heading at first (0x4A20D0); guided rockets look at their target every few ticks (0x49F280).
                projectile.Yaw = (unit.Heading + stats.MountYaw + unit.Weapons[index].TurretYaw) & 0xFFFF;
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
                _projectiles.RemoveAt(i--);
        }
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
                    projectile.TargetUnitId = 0; // flies on to the last point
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

    /// <summary>Artillery: along its <see cref="BallisticPath"/>; it bursts at the end (no object meets it on the way).</summary>
    private bool UpdateBallistic(Projectile projectile)
    {
        projectile.Age++;
        var (position, height) = projectile.Path.At(projectile.Age);
        projectile.Position = position;
        projectile.Height = height;
        return projectile.Age < projectile.Path.Duration || Burst(projectile, projectile.Target, SurfaceHeight(projectile.Target, projectile.Layer), null);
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
    /// lost when the target is more than half a cell beyond range or the weapon no longer aims at it, or when its shooter
    /// is gone, disabled, without power or no longer carries the weapon (0x49E670). The line of fire is not traced again.
    /// </summary>
    private bool UpdateBeam(Projectile projectile)
    {
        projectile.Age++;
        if (Find(projectile.TargetUnitId) is not { IsAlive: true } target)
            return false;
        if (BeamBroken(projectile, target))
        {
            _events.Add(new BeamEnded(Tick, projectile.Id));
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

    private bool BeamBroken(Projectile projectile, Unit target)
    {
        if (Find(projectile.ShooterId) is not { IsAlive: true } shooter || shooter.IsDisabled || !shooter.HasPower ||
            projectile.WeaponIndex < 0 || projectile.WeaponIndex >= shooter.Weapons.Count)
            return true;
        var weapon = shooter.Weapons[projectile.WeaponIndex];
        if (!ReferenceEquals(weapon.Stats, projectile.Weapon) || target.Layer != shooter.Layer)
            return true;
        var (aim, aimHeight) = AimPointOf(shooter.Position, target);
        if (WeaponDistance(shooter, weapon.Stats, target, aim, aimHeight) > RangeOf(shooter, weapon.Stats) + Fix.Half)
            return true;
        var toAim = aim - shooter.Position;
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
    /// A direct missile on the ground (0x49D8B0): the building on the cell, or the unit holding it if its position is within
    /// half a cell in space (0x498770), takes the full damage, whoever's it is.
    /// </summary>
    private void GroundHit(Projectile projectile, FixVec2 at, Fix height)
    {
        var (x, y) = at.Cell;
        var ground = SurfaceHeight(at, projectile.Layer);
        Unit? hit = StructureAt(projectile.Layer, x, y);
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
        if (projectile.Flight != ShotFlight.Sonic)
            _events.Add(new ProjectileImpact(Tick, projectile.Id, projectile.Weapon.Id, at, projectile.Layer));
        HitMinesInArea(projectile.Owner, projectile.ShooterId, at, projectile.Layer, projectile.AreaRadius, projectile.Damage);
    }

    /// <summary>
    /// One tick of an area wave (0x49DA90, 0x49E220): its edge moves out a quarter cell, and everything the edge passes takes
    /// damage × (R − d) / R. Friend and foe on its layer are struck, the shooter too; the distance is the octagonal one in
    /// space with the height difference counted twice. A sonic wave measures on the ground (largest + smallest / 2) and
    /// spares the shooter's side, its allies and aircraft; a bomb's spares aircraft.
    /// </summary>
    private bool UpdateWave(Projectile projectile)
    {
        projectile.Age++;
        var outer = WaveStep * projectile.Age;
        var inner = outer - WaveStep;
        var radius = projectile.AreaRadius;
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
            if (d < inner || d >= outer || d >= radius)
                continue;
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
