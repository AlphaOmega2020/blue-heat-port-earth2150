using Earth2150.Simulation.Combat;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Units;

namespace Earth2150.Simulation;

/// <summary>
/// Fire at the ground (the original's AttackOnPoint, issue #10): units with area-damage weapons close in to the range of a cell and
/// shell it until stopped or given another order. The shells are ordinary projectiles aimed at the cell: nothing homes on
/// them, and the damage is the weapon's area damage to the hostile units around the impact point. Fire goes into the fog too.
/// Weapons without an area (bullets, lasers) have no effect on the ground; they go on shooting what is in range as usual.
/// </summary>
public sealed partial class SimWorld
{
    private void ApplyAttackPoint(AttackPointCommand command)
    {
        var layer = command.Layer == UndergroundLayer && HasUnderground ? UndergroundLayer : SurfaceLayer;
        var nav = NavFor(layer);
        var cell = (X: System.Math.Clamp(command.X, 0, nav.Width - 1), Y: System.Math.Clamp(command.Y, 0, nav.Height - 1));
        foreach (var unit in OwnedUnits(command.Player, command.UnitIds))
        {
            if (unit.IsStructure || unit.Stats.AreaWeaponRange <= Fix.Zero)
                continue;
            unit.AttackOrderTargetId = 0;
            unit.AttackMoving = false;
            unit.AutoHarvest = false;
            unit.Harvest = HarvestState.Idle;
            unit.AttackPoint = cell;
            unit.AttackPointLayer = layer;
            unit.Order = UnitOrder.AttackPoint;
            unit.Path.Clear();
            unit.PathIndex = 0;
            unit.RepathCountdown = 0;
        }
    }

    /// <summary>
    /// A unit shelling a cell stands once the cell is within its area weapons' range and otherwise walks towards it (a new search
    /// when its path has run out, at most every few seconds). Returns true when the unit does not move this tick.
    /// </summary>
    private bool UpdateAttackPointMovement(Unit unit)
    {
        var range = unit.Stats.AreaWeaponRange;
        var center = FixVec2.CellCenter(unit.AttackPoint.X, unit.AttackPoint.Y);
        if (unit.Layer == unit.AttackPointLayer && (center - unit.Position).LengthSquared <= range * range)
        {
            unit.Path.Clear();
            unit.PathIndex = 0;
            return true;
        }

        if (unit.Path.Count == 0 && --unit.RepathCountdown <= 0)
        {
            PlanPath(unit, unit.AttackPoint, unit.AttackPointLayer);
            unit.RepathCountdown = unit.Path.Count == 0 ? RepathInterval * 5 : RepathInterval; // nowhere to go: look again later
        }

        return false;
    }

    /// <summary>Aims and fires one area weapon of a unit at the cell it is ordered to shell.</summary>
    private void UpdateGroundWeapon(Unit unit, int index, WeaponState weapon)
    {
        var stats = weapon.Stats;
        var point = FixVec2.CellCenter(unit.AttackPoint.X, unit.AttackPoint.Y);
        var toPoint = point - unit.Position;
        var absolute = BinaryAngle.Atan2(toPoint.Y, toPoint.X);
        var desiredRelative = BinaryAngle.Delta(unit.Heading + stats.MountYaw, absolute);
        if (stats.YawHalfRange < 32768)
            desiredRelative = System.Math.Clamp(desiredRelative, -stats.YawHalfRange, stats.YawHalfRange);
        weapon.TurretYaw = BinaryAngle.TurnTowards(weapon.TurretYaw, desiredRelative, stats.TurnRate);

        if (unit.Layer != unit.AttackPointLayer || !IsReady(weapon) || toPoint.LengthSquared > stats.Range * stats.Range)
            return;
        if (System.Math.Abs(BinaryAngle.Delta(unit.Heading + stats.MountYaw + weapon.TurretYaw, absolute)) > AimTolerance)
            return;
        FireAtPoint(unit, index, weapon, point);
    }

    private void FireAtPoint(Unit unit, int index, WeaponState weapon, FixVec2 point)
    {
        var stats = weapon.Stats;
        var fired = stats.NeedsSupply && !Combat.AmmoFallback ? ConsumeRounds(weapon) : ConsumeShot(weapon);
        var (damage, _) = AmmoFor(unit.Owner, stats);
        var projectile = new Projectile
        {
            Id = _nextId++, Owner = unit.Owner, ShooterId = unit.Id, TargetUnitId = 0, Weapon = stats, Target = point, Layer = unit.Layer,
            Count = fired, Damage = damage, Homing = false,
        };
        projectile.Position = unit.Position;
        _events.Add(new WeaponFired(Tick, unit.Id, index, projectile.Id, unit.Position, point, unit.Layer));
        if (stats.ProjectileSpeed <= Fix.Zero)
            Impact(projectile);
        else
            _projectiles.Add(projectile);
    }
}
