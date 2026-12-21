using Earth2150.Simulation.Math;
using Earth2150.Simulation.Units;

namespace Earth2150.Simulation;

/// <summary>
/// Spatial index for the combat phases: every unit in a coarse bucket (<see cref="SpatialBucketCells"/> cells square)
/// of its layer, so enemy searches look at nearby units instead of all of them. It is rebuilt right before the
/// auto-engage and weapon phases (positions only change in movement and separation) and used only while
/// <see cref="_spatialValid"/>; otherwise searches scan every unit. Searches return exactly what a scan in id order
/// returns (ties go to the lowest id, which is the first in <see cref="_units"/>), so results are unchanged.
/// </summary>
public sealed partial class SimWorld
{
    private const int SpatialBucketShift = 3;
    private const int SpatialBucketCells = 1 << SpatialBucketShift;

    private List<Unit>[]? _spatialBuckets;
    private int _spatialWidth, _spatialHeight;
    private bool _spatialValid;
    private readonly List<int> _spatialUsed = [];

    /// <summary>DEBUG ONLY: every indexed search is checked against the full scan (throws on a mismatch).</summary>
    public static bool VerifySpatialSearches { get; set; }

    private void BuildSpatialIndex()
    {
        if (_spatialBuckets == null)
        {
            _spatialWidth = (Nav.Width + SpatialBucketCells - 1) >> SpatialBucketShift;
            _spatialHeight = (Nav.Height + SpatialBucketCells - 1) >> SpatialBucketShift;
            _spatialBuckets = new List<Unit>[2 * _spatialWidth * _spatialHeight];
            for (var i = 0; i < _spatialBuckets.Length; i++)
                _spatialBuckets[i] = [];
        }

        foreach (var index in _spatialUsed)
            _spatialBuckets[index].Clear();
        _spatialUsed.Clear();
        foreach (var unit in _units)
        {
            if ((uint)unit.Layer > 1)
            {
                // Not on one of the two layers: searches fall back to scanning every unit.
                _spatialValid = false;
                return;
            }

            var index = SpatialBucket(unit.Layer, SpatialColumn(unit.Position.X.FloorToInt()), SpatialRow(unit.Position.Y.FloorToInt()));
            var bucket = _spatialBuckets[index];
            if (bucket.Count == 0)
                _spatialUsed.Add(index);
            bucket.Add(unit);
        }

        _spatialValid = true;
    }

    private int SpatialColumn(int cellX) => System.Math.Clamp(cellX >> SpatialBucketShift, 0, _spatialWidth - 1);
    private int SpatialRow(int cellY) => System.Math.Clamp(cellY >> SpatialBucketShift, 0, _spatialHeight - 1);
    private int SpatialBucket(int layer, int column, int row) => (layer * _spatialHeight + row) * _spatialWidth + column;

    /// <summary>
    /// Nearest hostile unit within <paramref name="radius"/> that the unit's side can see (fog of war); with
    /// <paramref name="engageable"/> only one a weapon can fire at from where the unit stands (<see cref="CanEngage"/>:
    /// in range, the line of fire clear). That test is pure and runs last, only for a unit that would be the nearest so far,
    /// so both searches still return the same unit.
    /// </summary>
    private Unit? NearestEnemy(Unit unit, Fix radius, EnemyFilter filter = EnemyFilter.None, bool engageable = false)
    {
        if (!_spatialValid || (uint)unit.Layer > 1)
            return NearestEnemyScan(unit, radius, filter, engageable);

        var canTargetAir = CanTargetAir(unit);
        Unit? best = null;
        var bestDistance = Fix.MaxValue;
        var radiusSquared = radius * radius;
        // Buildings are aimed at their hit-target markers, up to BuildingAimReach from their position.
        var reach = engageable ? radius + BuildingAimReach : radius;
        var reachSquared = reach * reach;
        var position = unit.Position;
        int c0 = SpatialColumn((position.X - reach).FloorToInt()), c1 = SpatialColumn((position.X + reach).FloorToInt());
        int r0 = SpatialRow((position.Y - reach).FloorToInt()), r1 = SpatialRow((position.Y + reach).FloorToInt());
        for (var row = r0; row <= r1; row++)
        {
            for (var column = c0; column <= c1; column++)
            {
                foreach (var other in _spatialBuckets![SpatialBucket(unit.Layer, column, row)])
                {
                    if (!IsEnemyCandidate(unit, other, canTargetAir, filter))
                        continue;
                    var distance = (other.Position - position).LengthSquared;
                    if ((distance < bestDistance || (distance == bestDistance && other.Id < best!.Id)) && distance <= (other.IsStructure ? reachSquared : radiusSquared) &&
                        IsVisibleTo(unit.Owner, other) && (!engageable || CanEngage(unit, other)))
                    {
                        best = other;
                        bestDistance = distance;
                    }
                }
            }
        }

        if (VerifySpatialSearches && NearestEnemyScan(unit, radius, filter, engageable) is var reference && reference != best)
            throw new InvalidOperationException($"Spatial search mismatch for unit {unit.Id} at tick {Tick}: {best?.Id} instead of {reference?.Id}");
        return best;
    }

    /// <summary>The reference search: every unit in id order, the first nearest wins.</summary>
    private Unit? NearestEnemyScan(Unit unit, Fix radius, EnemyFilter filter = EnemyFilter.None, bool engageable = false)
    {
        var canTargetAir = CanTargetAir(unit);
        Unit? best = null;
        var bestDistance = Fix.MaxValue;
        var radiusSquared = radius * radius;
        var reach = engageable ? radius + BuildingAimReach : radius;
        var reachSquared = reach * reach;
        foreach (var other in _units)
        {
            if (!IsEnemyCandidate(unit, other, canTargetAir, filter))
                continue;
            var distance = (other.Position - unit.Position).LengthSquared;
            if (distance < bestDistance && distance <= (other.IsStructure ? reachSquared : radiusSquared) && IsVisibleTo(unit.Owner, other) && (!engageable || CanEngage(unit, other)))
            {
                best = other;
                bestDistance = distance;
            }
        }

        return best;
    }

    /// <summary>How far from its position a building's hit-target marker lies at most (LC's main base: 2.3 cells).</summary>
    private static readonly Fix BuildingAimReach = Fix.FromRatio(5, 2);

    private static bool CanTargetAir(Unit unit)
    {
        // An indexed loop: the HUD's cursor asks it too (TakesAttackOrder), a foreach over the list would box its enumerator.
        var weapons = unit.Weapons;
        for (var i = 0; i < weapons.Count; i++)
        {
            if (weapons[i].Stats.CanTargetAir)
                return true;
        }

        return false;
    }

    /// <summary>Filters of an automatic target before distance and sight (see <see cref="NearestEnemy"/>).</summary>
    private bool IsEnemyCandidate(Unit unit, Unit other, bool canTargetAir, EnemyFilter filter = EnemyFilter.None)
    {
        if (!other.IsAlive || other.Layer != unit.Layer || !AreHostile(unit.Owner, other.Owner))
            return false;
        if (other.IsAirborne && (!canTargetAir || (filter & EnemyFilter.NoAircraft) != 0))
            return false; // nothing on board can hit aircraft (or the searcher does not look for them)
        if (other.Stats.Works is WorksKind.Bridge || (other.Stats.Works is WorksKind.Wall && (filter & EnemyFilter.Walls) == 0))
            return false; // passive works (walls, bridges) are only attacked on order
        return true;
    }

    /// <summary>What an enemy search leaves out or lets in on top of the usual rules (platoons, see SimWorld.PlatoonCombat).</summary>
    [Flags]
    private enum EnemyFilter
    {
        None = 0,
        /// <summary>Aircraft are not looked for (the script's target mask 13 has water, ground and buildings).</summary>
        NoAircraft = 1,
        /// <summary>Walls count (mask 29). Bridges never do.</summary>
        Walls = 2,
    }
}
