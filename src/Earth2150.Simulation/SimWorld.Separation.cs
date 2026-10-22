using Earth2150.Simulation.Math;
using Earth2150.Simulation.Units;

namespace Earth2150.Simulation;

/// <summary>
/// Soft collision between ground units: overlapping units are pushed apart a little each tick (never into blocked
/// cells), so groups spread naturally instead of stacking. Pairs are visited in id order through a cell hash, so the
/// result is deterministic.
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>Minimum centre distance between two ground units (cells).</summary>
    public static readonly Fix UnitSpacing = Fix.FromRatio(7, 10);
    /// <summary>Fraction of the overlap resolved per tick (keeps motion smooth).</summary>
    private static readonly Fix SeparationRate = Fix.FromRatio(1, 3);

    private readonly Dictionary<int, List<Unit>> _cellBuckets = new();
    // Flat cell buckets (index = cell key + width + 1, so edge neighbours' keys stay in range) and the ones in use.
    private List<Unit>?[]? _collisionCells;
    private readonly List<int> _collisionUsed = [];

    /// <summary>
    /// Pairs within <see cref="UnitSpacing"/> are pushed apart, visiting units in id order and their neighbours through
    /// per-cell buckets filled in id order. Same visiting order as <see cref="ResolveCollisionsReference"/> (including
    /// its neighbour keys at the map edges, which wrap to the adjacent row), on flat arrays instead of a dictionary.
    /// </summary>
    private void ResolveCollisions()
    {
        int width = Nav.Width, height = Nav.Height, offset = width + 1;
        var cells = _collisionCells ??= new List<Unit>?[2 * width * height + 2 * offset];
        foreach (var index in _collisionUsed)
            cells[index]!.Clear();
        _collisionUsed.Clear();
        foreach (var unit in _units)
        {
            if (!unit.IsAlive || unit.IsStructure || unit.Stats.Movement == Navigation.MovementClass.Air || unit.LiftTicks > 0)
                continue;
            var (cx, cy) = unit.Position.Cell;
            if ((uint)unit.Layer > 1 || (uint)cx >= (uint)width || (uint)cy >= (uint)height)
            {
                ResolveCollisionsReference(); // off the grid (never expected): the general version
                return;
            }

            var index = (unit.Layer * height + cy) * width + cx + offset;
            var bucket = cells[index] ??= [];
            if (bucket.Count == 0)
                _collisionUsed.Add(index);
            bucket.Add(unit);
        }

        var spacingSquared = UnitSpacing * UnitSpacing;
        foreach (var a in _units)
        {
            if (!a.IsAlive || a.IsStructure || a.Stats.Movement == Navigation.MovementClass.Air || a.LiftTicks > 0)
                continue;
            var (ax, ay) = a.Position.Cell;
            for (var dy = -1; dy <= 1; dy++)
            {
                for (var dx = -1; dx <= 1; dx++)
                {
                    var index = (a.Layer * height + ay + dy) * width + ax + dx + offset;
                    if ((uint)index >= (uint)cells.Length || cells[index] is not { Count: > 0 } bucket)
                        continue;
                    foreach (var b in bucket)
                    {
                        if (b.Id <= a.Id || b.Layer != a.Layer)
                            continue;
                        var delta = b.Position - a.Position;
                        var distanceSquared = delta.LengthSquared;
                        if (distanceSquared >= spacingSquared)
                            continue;
                        Separate(a, b, delta, distanceSquared);
                    }
                }
            }
        }
    }

    /// <summary>The original dictionary version of <see cref="ResolveCollisions"/> (fallback).</summary>
    private void ResolveCollisionsReference()
    {
        foreach (var list in _cellBuckets.Values)
            list.Clear();
        foreach (var unit in _units)
        {
            // Units riding a tunnel entrance's lift stay put; layers are bucketed apart (they never collide).
            if (!unit.IsAlive || unit.IsStructure || unit.Stats.Movement == Navigation.MovementClass.Air || unit.LiftTicks > 0)
                continue;
            var (cx, cy) = unit.Position.Cell;
            var key = (unit.Layer * Nav.Height + cy) * Nav.Width + cx;
            if (!_cellBuckets.TryGetValue(key, out var bucket))
                _cellBuckets[key] = bucket = [];
            bucket.Add(unit);
        }

        var spacingSquared = UnitSpacing * UnitSpacing;
        foreach (var a in _units)
        {
            if (!a.IsAlive || a.IsStructure || a.Stats.Movement == Navigation.MovementClass.Air || a.LiftTicks > 0)
                continue;
            var (ax, ay) = a.Position.Cell;
            for (var dy = -1; dy <= 1; dy++)
            {
                for (var dx = -1; dx <= 1; dx++)
                {
                    if (!_cellBuckets.TryGetValue((a.Layer * Nav.Height + ay + dy) * Nav.Width + ax + dx, out var bucket))
                        continue;
                    foreach (var b in bucket)
                    {
                        if (b.Id <= a.Id || b.Layer != a.Layer)
                            continue;
                        var delta = b.Position - a.Position;
                        var distanceSquared = delta.LengthSquared;
                        if (distanceSquared >= spacingSquared)
                            continue;
                        Separate(a, b, delta, distanceSquared);
                    }
                }
            }
        }
    }

    private void Separate(Unit a, Unit b, FixVec2 delta, Fix distanceSquared)
    {
        FixVec2 direction;
        Fix distance;
        if (distanceSquared == Fix.Zero)
        {
            // Exactly on top of each other: split along a deterministic axis.
            direction = (a.Id + b.Id) % 2 == 0 ? new FixVec2(Fix.One, Fix.Zero) : new FixVec2(Fix.Zero, Fix.One);
            distance = Fix.Zero;
        }
        else
        {
            distance = Fix.Sqrt(distanceSquared);
            direction = new FixVec2(delta.X / distance, delta.Y / distance);
        }

        var push = (UnitSpacing - distance) * SeparationRate / 2;
        // Units following a path yield less, so a moving column keeps its momentum through idle units.
        var pushA = a.IsMoving && !b.IsMoving ? push / 2 : push;
        var pushB = b.IsMoving && !a.IsMoving ? push / 2 : push;
        TryShift(a, direction * -pushA);
        TryShift(b, direction * pushB);

        // Head-on: two units driving into each other along the line between them only push each other straight back,
        // and below about 2.3 cells per second (nearly every ground unit) that matches their steps, so they would stand
        // nose to nose for ever. Both also give way to their right and slide past each other (within the cell where
        // the way is one cell wide).
        if (a.IsMoving && b.IsMoving && distanceSquared != Fix.Zero)
        {
            var towards = BinaryAngle.Atan2(delta.Y, delta.X);
            if (System.Math.Abs(BinaryAngle.Delta(a.Heading, towards)) < HeadOnAngle &&
                System.Math.Abs(BinaryAngle.Delta(b.Heading, towards + BinaryAngle.FullTurn / 2)) < HeadOnAngle)
            {
                var side = new FixVec2(-direction.Y, direction.X) * push;
                TryShift(a, side);
                TryShift(b, side * -Fix.One);
            }
        }
    }

    /// <summary>Largest angle between a unit's heading and the other unit for a head-on meeting (binary angle, 90°).</summary>
    private const int HeadOnAngle = BinaryAngle.FullTurn / 4;

    private void TryShift(Unit unit, FixVec2 offset)
    {
        var target = unit.Position + offset;
        var (x, y) = target.Cell;
        var nav = NavFor(unit.Layer);
        var movement = unit.Stats.Movement;
        if (!nav.IsPassable(x, y, movement))
            return;
        // Never squeezed diagonally between two blocked cells: paths do not cut corners either, so a push keeps the unit
        // in its walkable area (it cannot end up in a pocket behind a building corner).
        var (cx, cy) = unit.Position.Cell;
        if (x != cx && y != cy && !nav.IsPassable(x, cy, movement) && !nav.IsPassable(cx, y, movement))
            return;
        unit.Position = target;
    }
}
