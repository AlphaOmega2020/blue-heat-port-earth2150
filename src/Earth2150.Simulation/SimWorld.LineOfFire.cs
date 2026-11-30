using Earth2150.Simulation.Math;
using Earth2150.Simulation.Units;

namespace Earth2150.Simulation;

/// <summary>
/// Weapon reach as the original measures it (Earth2150.exe; docs/formats/PAR.md "Combat model", "Range and line of
/// fire"):
/// <list type="bullet">
/// <item>Range is compared with the distance from the barrel (the unit's ground plus the weapon's mount height) to the
/// target's aim point (its hit-target marker: units HT1, buildings the marker nearest to the shooter), measured in space
/// with the original's integer approximation: the largest of |dx|, |dy|, |dz| plus half the middle one plus a quarter of
/// the smallest (0x453763). Bombs and sonic waves measure on the ground (largest plus half the other, 0x45384B).
/// An aircraft in flight counts at its height over the ground (<see cref="HeightOf"/>, a quarter cell per band above the
/// first), as shooter and as unit target; units on different layers are measured on the ground. A shot at a ground point
/// (<see cref="PointInReach"/>) is measured in space from the barrel to the ground there, also from an airborne shooter,
/// except for bombs and sonic waves.</item>
/// <item>Direct-fire weapons (laser, electro, chain gun and cannon, ion, plasma) need a clear line through the terrain:
/// the original traces the shot in quarter-cell steps from the barrel to the aim point and holds fire when the ground
/// is in the way ("inRangeBadHit", 0x44DC40, 0x453BF0); its unit scripts then move the unit until the line is clear.
/// Here units with an attack keep closing in on the target instead.</item>
/// </list>
/// Everything is integer arithmetic on the deterministic terrain heights (<see cref="Heights"/>); without heights the
/// ground is flat and nothing blocks.
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>Step of the line-of-fire trace: a quarter cell, as the original's (0x44DC40: 64 of 256 units).</summary>
    private const long LineStepRaw = Fix.OneRaw / 4;

    /// <summary>
    /// The ground must rise this much above the line before it blocks it (1/8 cell): bumps of the terrain between two
    /// units on a slope, whose barrels and aim points are only 0.1-0.4 cells above the ground, do not block.
    /// </summary>
    public static readonly Fix LineOfFireTolerance = Fix.FromRatio(1, 8);

    /// <summary>The start of the line, inside the shooter's own body, is not traced.</summary>
    private static readonly Fix LineStartSkip = Fix.FromRatio(1, 4);

    /// <summary>The end of the line, inside the target's body, is not traced (the original's trace ends where it meets the target).</summary>
    private static readonly Fix LineEndSkip = Fix.Half;

    /// <summary>
    /// Height of the surface (the ground, or water above it, or a bridge deck) at a position, in cells: bilinear over the
    /// terrain's vertices like the drawn terrain. Zero without heights and underground (the tunnels' floor is flat).
    /// </summary>
    public Fix SurfaceHeight(FixVec2 position, int layer = SurfaceLayer)
    {
        var heights = Heights;
        if (heights == null || layer != SurfaceLayer)
            return Fix.Zero;
        var x = System.Math.Clamp(position.X.Raw, 0, (long)(heights.VerticesX - 1) << Fix.FractionBits);
        var y = System.Math.Clamp(position.Y.Raw, 0, (long)(heights.VerticesY - 1) << Fix.FractionBits);
        int ix = (int)(x >> Fix.FractionBits), iy = (int)(y >> Fix.FractionBits);
        long h00 = Surface(heights, ix, iy), h10 = Surface(heights, ix + 1, iy);
        long h01 = Surface(heights, ix, iy + 1), h11 = Surface(heights, ix + 1, iy + 1);
        if (Nav.IsDeck(ix, iy))
            return Fix.FromRaw(System.Math.Max(System.Math.Max(h00, h10), System.Math.Max(h01, h11)) << (Fix.FractionBits - 8));
        long fx = x & (Fix.OneRaw - 1), fy = y & (Fix.OneRaw - 1);
        var top = h00 * (Fix.OneRaw - fx) + h10 * fx;
        var bottom = h01 * (Fix.OneRaw - fx) + h11 * fx;
        // Vertex heights are 8.8 (256 per cell); the two weights add 32 fraction bits: 8 + 32 - 16 = 24 to drop.
        return Fix.FromRaw((top * (Fix.OneRaw - fy) + bottom * fy) >> 24);

        static long Surface(Navigation.TerrainHeights h, int vx, int vy) => System.Math.Max(h[vx, vy], h.WaterAt(vx, vy));
    }

    /// <summary>The original's distance approximation in space: largest + middle / 2 + smallest / 4 of the absolute differences.</summary>
    public static Fix OctagonalDistance(Fix dx, Fix dy, Fix dz)
    {
        long a = System.Math.Abs(dx.Raw), b = System.Math.Abs(dy.Raw), c = System.Math.Abs(dz.Raw);
        if (a < b)
            (a, b) = (b, a);
        if (b < c)
            (b, c) = (c, b);
        if (a < b)
            (a, b) = (b, a);
        return Fix.FromRaw(a + (b >> 1) + (c >> 2));
    }

    /// <summary>The original's distance approximation on the ground: largest + smallest / 2 of the absolute differences.</summary>
    public static Fix OctagonalDistance(Fix dx, Fix dy)
    {
        long a = System.Math.Abs(dx.Raw), b = System.Math.Abs(dy.Raw);
        return Fix.FromRaw(a >= b ? a + (b >> 1) : b + (a >> 1));
    }

    /// <summary>
    /// Where a shot from <paramref name="from"/> at <paramref name="target"/> aims, and that point's height above the
    /// ground there: a unit at its position, at the height of its first hit-target marker; a building at the marker
    /// nearest to the shooter (the original's nearest present HT slot, 0x41D1F0), turned with the building in quarter
    /// turns. Without markers: the position at ground height. A building hanging in its delivery is aimed at its position at the
    /// base of its hull (<see cref="HeightOf"/>), where shots in flight meet it as an aircraft (half a cell on each axis).
    /// </summary>
    public (FixVec2 Point, Fix Height) AimPointOf(FixVec2 from, Unit target)
    {
        var points = target.Stats.AimPoints;
        if (points.Count == 0 || target.InDelivery)
            return (target.Position, Fix.Zero);
        if (!target.IsStructure)
            return (target.Position, points[0].Z);

        var quarter = ((target.Heading + 8192) >> 14) & 3;
        var best = target.Position;
        var height = Fix.Zero;
        var bestDistance = Fix.MaxValue;
        for (var i = 0; i < points.Count; i++) // an index loop: foreach over the interface would box its enumerator, and this runs per beam per tick
        {
            var point = points[i];
            var offset = quarter switch
            {
                1 => new FixVec2(-point.Y, point.X),
                2 => new FixVec2(-point.X, -point.Y),
                3 => new FixVec2(point.Y, -point.X),
                _ => new FixVec2(point.X, point.Y),
            };
            var candidate = target.Position + offset;
            var distance = OctagonalDistance(candidate.X - from.X, candidate.Y - from.Y);
            if (distance < bestDistance)
            {
                best = candidate;
                height = point.Z;
                bestDistance = distance;
            }
        }

        return (best, height);
    }

    /// <summary>
    /// Distance from <paramref name="unit"/>'s barrel (<paramref name="weapon"/>'s mount height above its ground; none
    /// given: the ground) to an aim point, as the original measures it (see the class summary).
    /// </summary>
    public Fix WeaponDistance(Unit unit, WeaponStats? weapon, Unit target, FixVec2 aim, Fix aimHeight)
    {
        var dx = aim.X - unit.Position.X;
        var dy = aim.Y - unit.Position.Y;
        if (weapon is { FlatRange: true } || unit.Layer != target.Layer)
            return OctagonalDistance(dx, dy);
        // In space: an aircraft in flight counts at its height over the ground (HeightOf).
        var barrel = HeightOf(unit) + (weapon?.MountHeight ?? Fix.Zero);
        var point = HeightOfAim(target, aim, aimHeight);
        return OctagonalDistance(dx, dy, point - barrel);
    }

    /// <summary>Whether <paramref name="weapon"/> of <paramref name="unit"/> reaches <paramref name="target"/> (range only, see <see cref="WeaponDistance"/>).</summary>
    public bool InWeaponRange(Unit unit, WeaponStats weapon, Unit target)
    {
        var (aim, height) = AimPointOf(unit.Position, target);
        return WeaponDistance(unit, weapon, target, aim, height) <= RangeOf(unit, weapon);
    }

    /// <summary>The original's missile type of sonic weapons, whose range is three quarters of RangeOfFire (0x4554CC).</summary>
    private const int SonicAmmoType = 8;

    /// <summary>
    /// Range of <paramref name="weapon"/> on <paramref name="unit"/> in cells: the weapon's plus the experience bonus
    /// (EXPERIENCE_PARAM [5]) plus the PlusRangeOfFire of the ammunition its owner fires (SimWorld.AmmoFor), which the
    /// original adds to RangeOfFire before the sonic weapons' three quarters (Earth2150.exe 0x4554C0). The weapon's own
    /// range already carries the three quarters (the rules adapter). Every range check of the unit goes through here.
    /// </summary>
    public Fix RangeOf(Unit unit, WeaponStats weapon)
    {
        var bonus = unit.Bonus.RangeCells + AmmoFor(unit.Owner, weapon).PlusRange;
        if (bonus == 0)
            return weapon.Range;
        return weapon.Range + (weapon.AmmoType == SonicAmmoType ? Fix.FromRatio(bonus * 3, 4) : Fix.FromInt(bonus));
    }

    /// <summary>
    /// The longest range of the unit's weapons that engage units, with its experience and ammunition (see
    /// <see cref="RangeOf"/>).
    /// </summary>
    public Fix MaxRangeOf(Unit unit)
    {
        var best = Fix.Zero;
        var weapons = unit.Stats.Weapons;
        for (var i = 0; i < weapons.Count; i++)
        {
            if (!weapons[i].NoUnitTargets)
                best = Fix.Max(best, RangeOf(unit, weapons[i]));
        }

        return best;
    }

    /// <summary>
    /// Whether <paramref name="target"/> lies within <paramref name="range"/> of the unit, measured from its longest-range
    /// weapon's barrel (movement and engagement: close in until in range).
    /// </summary>
    private bool InRange(Unit unit, Unit target, Fix range)
    {
        var (aim, height) = AimPointOf(unit.Position, target);
        return WeaponDistance(unit, unit.Stats.ReachWeapon, target, aim, height) <= range;
    }

    /// <summary>
    /// Whether a shot of <paramref name="weapon"/> from <paramref name="unit"/> at <paramref name="target"/> clears the
    /// terrain and the units and buildings in the way (always for weapons that do not need it and for aircraft; without
    /// heights and underground only the objects are traced, see <see cref="TracesObjects"/>).
    /// </summary>
    public bool HasLineOfFire(Unit unit, WeaponStats weapon, Unit target)
    {
        var (aim, height) = AimPointOf(unit.Position, target);
        return HasLineOfFire(unit, weapon, target, aim, height);
    }

    private bool HasLineOfFire(Unit unit, WeaponStats weapon, Unit target, FixVec2 aim, Fix aimHeight)
    {
        if (!TracesObjects(unit, weapon, target))
            return true;
        var from = TraceStart(unit, weapon);
        var to = SurfaceHeight(aim, unit.Layer) + aimHeight;
        return (!TracesTerrain(unit, target) || LineIsClear(unit.Position, from, aim, to)) && FirstInLine(unit, weapon, target, aim, from, to) == null;
    }

    /// <summary>
    /// Whether the terrain blocks the line from the unit's reach weapon to the target before any unit or building standing in it
    /// does (see <see cref="ShotTarget"/>: the trace stops at the first obstacle, so an enemy before a hill takes the shot):
    /// what makes an attacker give up when no way leads any closer.
    /// </summary>
    private bool TerrainHides(Unit unit, Unit target)
    {
        if (unit.Stats.ReachWeapon is not { } weapon || !TracesObjects(unit, weapon, target) || !TracesTerrain(unit, target))
            return false;
        var (aim, height) = AimPointOf(unit.Position, target);
        var from = TraceStart(unit, weapon);
        var to = SurfaceHeight(aim, unit.Layer) + height;
        var blocked = FirstBlockedStep(unit.Position, from, aim, to);
        if (blocked == NoStep)
            return false;
        FirstInLine(unit, weapon, target, aim, from, to, out var objectStep);
        return blocked <= objectStep; // no object first in the line: its step is NoStep
    }

    /// <summary>
    /// Whether a building that is not hostile to the unit (its own side's, an ally's, a neutral one) stands first in the line
    /// from its reach weapon to the target (see <see cref="FirstInLine"/>): it holds the shot as <see cref="ShotTarget"/> does
    /// and, unlike a unit, will never move away; what makes an attacker give up when no way leads any closer.
    /// </summary>
    private bool OwnBuildingHolds(Unit unit, Unit target)
    {
        if (unit.Stats.ReachWeapon is not { } weapon || !TracesObjects(unit, weapon, target))
            return false;
        var (aim, height) = AimPointOf(unit.Position, target);
        return FirstInLine(unit, weapon, target, aim, TraceStart(unit, weapon), SurfaceHeight(aim, unit.Layer) + height) is { IsStructure: true } first &&
            !AreHostile(unit.Owner, first.Owner);
    }

    /// <summary>
    /// Whether a shot of the weapon at the target has its units and buildings in the line traced at all (types with a line of
    /// fire, both on the same layer, neither flying; also underground and on a map without heights).
    /// </summary>
    private static bool TracesObjects(Unit unit, WeaponStats weapon, Unit target) =>
        weapon.LineOfFire && unit.Layer == target.Layer && !unit.IsAirborne && !target.IsAirborne;

    /// <summary>Whether the terrain is traced too, once the objects are (<see cref="TracesObjects"/>): heights, on the surface.</summary>
    private bool TracesTerrain(Unit unit, Unit target) =>
        Heights != null && unit.Layer == SurfaceLayer && target.Layer == SurfaceLayer;

    /// <summary>Where the trace starts: the barrel, 80 position units higher for electro bolts, bullets and shells (AmmoType 3-5; 0x44DC40).</summary>
    private Fix TraceStart(Unit unit, WeaponStats weapon) =>
        SurfaceHeight(unit.Position, unit.Layer) + weapon.MountHeight + (weapon.AmmoType is >= 3 and <= 5 ? Fix.FromRatio(80, 256) : Fix.Zero);

    /// <summary>
    /// What a shot of <paramref name="weapon"/> at <paramref name="target"/> hits first in its line of fire (Earth2150.exe
    /// 0x4511B0 around 0x451E8C): the target when the line is clear; an enemy standing first in it, which then takes the shot;
    /// null when the ground or anything else (an own, allied or neutral unit or building) is in the way and the shot is held.
    /// The trace stops at the first obstacle, terrain or object: an enemy standing first in the line takes the shot even when
    /// a hill rises behind it, and a hill in front of it holds the shot.
    /// </summary>
    private Unit? ShotTarget(Unit unit, WeaponStats weapon, Unit target, FixVec2 aim, Fix aimHeight)
    {
        if (!TracesObjects(unit, weapon, target))
            return target;
        var from = TraceStart(unit, weapon);
        var to = SurfaceHeight(aim, unit.Layer) + aimHeight;
        var blocked = TracesTerrain(unit, target) ? FirstBlockedStep(unit.Position, from, aim, to) : NoStep;
        if (FirstInLine(unit, weapon, target, aim, from, to, out var objectStep) is not { } first)
            return blocked == NoStep ? target : null;
        if (blocked <= objectStep)
            return null; // the terrain is in the way first (a unit raises the surface of its cell, so at the same step it is the ground that blocks)
        return AreHostile(unit.Owner, first.Owner) ? first : null;
    }

    /// <summary>The step number of a trace that found nothing.</summary>
    private const long NoStep = long.MaxValue;

    /// <summary>
    /// The first building or ground unit other than the shooter and the target whose roof the line of fire passes under, in
    /// the trace's quarter-cell steps (0x44DC40 through the point test 0x4A3020: a unit raises the surface of the cell it holds
    /// to its body's top, 0x4B21D0); null when the line reaches the target first or meets nothing. The range check reports
    /// such a line as a bad hit too (0x453DD0), so units neither engage through it nor pick its target. Without a target (a
    /// shot at a ground point) the line runs to the point and the first object holding a cell under it is returned, the one
    /// at the point included.
    /// </summary>
    private Unit? FirstInLine(Unit unit, WeaponStats weapon, Unit? target, FixVec2 aim, Fix fromHeight, Fix toHeight) =>
        FirstInLine(unit, weapon, target, aim, fromHeight, toHeight, out _);

    /// <summary><see cref="FirstInLine(Unit, WeaponStats, Unit?, FixVec2, Fix, Fix)"/> with the trace's step at which it meets the object (<see cref="NoStep"/>: none).</summary>
    private Unit? FirstInLine(Unit unit, WeaponStats weapon, Unit? target, FixVec2 aim, Fix fromHeight, Fix toHeight, out long step)
    {
        step = NoStep;
        var delta = aim - unit.Position;
        var length = delta.Length.Raw;
        if (length <= LineStepRaw)
            return null;
        var steps = (length + LineStepRaw - 1) / LineStepRaw;
        var rise = toHeight.Raw - fromHeight.Raw;
        for (long i = 1; i <= steps; i++)
        {
            var point = new FixVec2(Fix.FromRaw(unit.Position.X.Raw + delta.X.Raw * i / steps), Fix.FromRaw(unit.Position.Y.Raw + delta.Y.Raw * i / steps));
            var (x, y) = point.Cell;
            if (HolderOf(unit.Layer, x, y, SurfaceHeight(point, unit.Layer), unit.Id, out var roof) is not { } holder)
                continue;
            if (holder.Id == target?.Id)
                return null;
            if (Fix.FromRaw(fromHeight.Raw + rise * i / steps) < roof)
            {
                step = i;
                return holder;
            }
        }

        return null;
    }

    /// <summary>
    /// Traces the straight line from (<paramref name="from"/>, <paramref name="fromHeight"/>) to (<paramref name="to"/>,
    /// <paramref name="toHeight"/>) over the surface in quarter-cell steps: false where the surface rises above it by more
    /// than <see cref="LineOfFireTolerance"/> (the ends inside the shooter's and the target's bodies are skipped).
    /// </summary>
    public bool LineIsClear(FixVec2 from, Fix fromHeight, FixVec2 to, Fix toHeight) => FirstBlockedStep(from, fromHeight, to, toHeight) == NoStep;

    /// <summary>The step of the trace of <see cref="LineIsClear"/> at which the surface first blocks the line (<see cref="NoStep"/>: it is clear).</summary>
    private long FirstBlockedStep(FixVec2 from, Fix fromHeight, FixVec2 to, Fix toHeight)
    {
        var delta = to - from;
        var length = delta.Length.Raw;
        if (length <= LineStartSkip.Raw + LineEndSkip.Raw)
            return NoStep;
        var steps = (length + LineStepRaw - 1) / LineStepRaw;
        var rise = toHeight.Raw - fromHeight.Raw;
        for (long i = 1; i < steps; i++)
        {
            var along = length * i / steps;
            if (along < LineStartSkip.Raw)
                continue;
            if (length - along < LineEndSkip.Raw)
                break;
            var point = new FixVec2(Fix.FromRaw(from.X.Raw + delta.X.Raw * i / steps), Fix.FromRaw(from.Y.Raw + delta.Y.Raw * i / steps));
            var line = fromHeight.Raw + rise * i / steps;
            if (line + LineOfFireTolerance.Raw < SurfaceHeight(point).Raw)
                return i;
        }

        return NoStep;
    }

    /// <summary>
    /// Whether one of the unit's weapons can fire at <paramref name="target"/> from where it stands: it can hit that kind
    /// of target, the target is in its range and the line of fire is clear. When nothing on board can hit the target at
    /// all (an aircraft for ground-only guns), the reach weapon's range alone decides, as before.
    /// </summary>
    internal bool CanEngage(Unit unit, Unit target)
    {
        if (target.Layer != unit.Layer)
            return false;
        var (aim, height) = AimPointOf(unit.Position, target);
        var any = false;
        for (var i = 0; i < unit.Weapons.Count; i++)
        {
            var weapon = unit.Weapons[i].Stats;
            if (target.IsAirborne && !weapon.CanTargetAir)
                continue;
            any = true;
            if (WeaponDistance(unit, weapon, target, aim, height) <= RangeOf(unit, weapon) && HasLineOfFire(unit, weapon, target, aim, height))
                return true;
        }

        return !any && WeaponDistance(unit, unit.Stats.ReachWeapon, target, aim, height) <= MaxRangeOf(unit);
    }
}
