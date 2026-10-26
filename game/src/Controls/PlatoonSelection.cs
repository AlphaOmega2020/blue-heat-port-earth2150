using Earth2150.Simulation;
using Earth2150.Simulation.Units;

namespace Earth2150.Controls;

/// <summary>
/// Platoons and the selection (issue #10). As in the original (the selection routine at 0x47FED0), selecting a member
/// selects the whole platoon and deselecting one deselects it: an order that names every member is a platoon order (a
/// partial order sets the named units apart, see SimWorld.PlatoonMovement), so the selection is always closed over
/// platoons. Engine-free (the simulation only), so tests/Earth2150.Controls.Tests links this file.
/// </summary>
public static class PlatoonSelection
{
    /// <summary>Adds <paramref name="ids"/> and, for every unit in a platoon, all members of that platoon to <paramref name="into"/>.</summary>
    public static void Expand(SimWorld world, IEnumerable<int> ids, ICollection<int> into)
    {
        foreach (var id in ids)
        {
            into.Add(id);
            if (world.Find(id) is { PlatoonId: not 0 } unit && world.FindPlatoon(unit.PlatoonId) is { } platoon)
            {
                foreach (var member in platoon.Members)
                    into.Add(member.UnitId);
            }
        }
    }

    /// <summary>
    /// Adds the members of the selected units' platoons that are missing from <paramref name="selected"/> (membership changes
    /// on ticks: units join, are taken over by another platoon, or leave). Allocation-free; true when something was added.
    /// </summary>
    public static bool Close(SimWorld world, HashSet<int> selected, List<int> scratch)
    {
        scratch.Clear();
        foreach (var id in selected)
        {
            if (world.Find(id) is not { PlatoonId: not 0 } unit || world.FindPlatoon(unit.PlatoonId) is not { } platoon)
                continue;
            var members = platoon.Members;
            for (var i = 0; i < members.Count; i++)
            {
                if (!selected.Contains(members[i].UnitId))
                    scratch.Add(members[i].UnitId);
            }
        }

        foreach (var id in scratch)
            selected.Add(id);
        return scratch.Count > 0;
    }

    /// <summary>
    /// Whether adding units to platoon <paramref name="platoonId"/> (the add mode, Shift for several) goes on after the selection
    /// changed: every unit added joins the selection (<see cref="Close"/>), so that is no reason to stop; the platoon no longer
    /// being among the <paramref name="selected"/> platoons (another selection, the platoon disbanded) is.
    /// </summary>
    public static bool KeepsAddMode(IReadOnlyList<Platoon> selected, int platoonId)
    {
        foreach (var platoon in selected)
        {
            if (platoon.Id == platoonId)
                return true;
        }

        return false;
    }

    /// <summary>The player's platoons in id order, which is the order of the tray and of the select-platoon keys.</summary>
    public static void OwnPlatoons(SimWorld world, int player, List<Platoon> into)
    {
        into.Clear();
        foreach (var platoon in world.Platoons)
        {
            if (platoon.Owner == player)
                into.Add(platoon);
        }
    }

    /// <summary>Splits a selection into the platoons it holds (each once, id order) and the loose units that could join a platoon (id order).</summary>
    public static void Split(SimWorld world, IEnumerable<int> selection, List<Platoon> platoons, List<Unit> joinable)
    {
        platoons.Clear();
        joinable.Clear();
        foreach (var id in selection.Order())
        {
            if (world.Find(id) is not { } unit)
                continue;
            if (unit.PlatoonId != 0)
            {
                if (world.FindPlatoon(unit.PlatoonId) is { } platoon && !platoons.Contains(platoon))
                    platoons.Add(platoon);
            }
            else if (world.CanJoinPlatoon(unit))
            {
                joinable.Add(unit);
            }
        }

        platoons.Sort((a, b) => a.Id.CompareTo(b.Id));
    }

    /// <summary>
    /// The unit ids for a new platoon, leader first: the leader is the unit of the most common kind (ground, aircraft, ships) that
    /// stands nearest the group's centre, the lowest id on ties; the rest follow in id order. The order travels in the command,
    /// so every peer builds the same platoon. Integer maths only.
    /// </summary>
    public static List<int> CreateOrder(IReadOnlyList<Unit> units)
    {
        var result = new List<int>(units.Count);
        if (units.Count == 0)
            return result;
        var counts = new Dictionary<PlatoonKind, int>();
        foreach (var unit in units)
        {
            var kind = SimWorld.PlatoonKindOf(unit);
            counts[kind] = counts.GetValueOrDefault(kind) + 1;
        }

        var best = units.Select(SimWorld.PlatoonKindOf).Distinct().OrderByDescending(k => counts[k]).ThenBy(k => (int)k).First();
        long sumX = 0, sumY = 0;
        foreach (var unit in units)
        {
            var cell = unit.Position.Cell;
            sumX += cell.X;
            sumY += cell.Y;
        }

        var (centerX, centerY) = (sumX / units.Count, sumY / units.Count);
        Unit? leader = null;
        long leaderDistance = long.MaxValue;
        foreach (var unit in units.OrderBy(u => u.Id))
        {
            if (SimWorld.PlatoonKindOf(unit) != best)
                continue;
            var cell = unit.Position.Cell;
            var distance = (cell.X - centerX) * (cell.X - centerX) + (cell.Y - centerY) * (cell.Y - centerY);
            if (distance < leaderDistance)
            {
                leader = unit;
                leaderDistance = distance;
            }
        }

        result.Add(leader!.Id);
        foreach (var unit in units.OrderBy(u => u.Id))
        {
            if (unit.Id != leader.Id)
                result.Add(unit.Id);
        }

        return result;
    }
}
