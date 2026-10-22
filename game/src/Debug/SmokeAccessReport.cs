using Earth2150.Simulation;
using Godot;

namespace Earth2150.Debug;

/// <summary>
/// DEBUG ONLY (--smoke-levels): what <see cref="SimWorld.AuditAccess"/> finds on each level, once after loading and once
/// after the simulated minute. Production buildings whose door opens onto blocked ground or a pocket
/// (<c>exit</c>: their units leave on another side; <c>sealed</c>: no open ground next to them at all), units standing on
/// blocked cells (they drive out by themselves) and units in pockets. Prints <c>SMOKE ACCESS level: ...</c> for levels
/// with findings and a <c>SMOKE ACCESS SUMMARY</c> at the end.
/// </summary>
public sealed class SmokeAccessReport
{
    private int _levels, _flagged, _exits, _sealed, _blocked, _blockedAfter, _pockets, _pocketsAfter;

    public void Add(string level, IReadOnlyList<AccessIssue> atLoad, IReadOnlyList<AccessIssue> after)
    {
        _levels++;
        int Count(IReadOnlyList<AccessIssue> issues, AccessIssueKind kind) => issues.Count(i => i.Kind == kind);
        _exits += Count(atLoad, AccessIssueKind.ExitBlocked);
        _sealed += Count(atLoad, AccessIssueKind.FactorySealed);
        _blocked += Count(atLoad, AccessIssueKind.UnitOnBlockedCell);
        _pockets += Count(atLoad, AccessIssueKind.UnitInPocket);
        _blockedAfter += Count(after, AccessIssueKind.UnitOnBlockedCell);
        _pocketsAfter += Count(after, AccessIssueKind.UnitInPocket);
        if (atLoad.Count == 0 && after.Count == 0)
            return;

        _flagged++;
        static string Describe(AccessIssue i) => i.Kind switch
        {
            AccessIssueKind.ExitBlocked => $"exit {i.TypeId}#{i.UnitId} P{i.Owner} door ({i.X},{i.Y}) area {i.Area}",
            AccessIssueKind.FactorySealed => $"sealed {i.TypeId}#{i.UnitId} P{i.Owner} door ({i.X},{i.Y})",
            AccessIssueKind.UnitOnBlockedCell => $"blocked {i.TypeId}#{i.UnitId} P{i.Owner} ({i.X},{i.Y}) L{i.Layer}",
            _ => $"pocket {i.TypeId}#{i.UnitId} P{i.Owner} ({i.X},{i.Y}) L{i.Layer} area {i.Area}",
        };
        var listed = string.Join("; ", atLoad.Take(12).Select(Describe)) + (atLoad.Count > 12 ? $"; +{atLoad.Count - 12} more" : "");
        var later = after.Where(i => i.Kind is AccessIssueKind.UnitOnBlockedCell or AccessIssueKind.UnitInPocket).ToList();
        GD.Print($"SMOKE ACCESS {level}: at load {atLoad.Count} [{listed}]; after 60 s {later.Count(i => i.Kind == AccessIssueKind.UnitOnBlockedCell)} on " +
                 $"blocked cells, {later.Count(i => i.Kind == AccessIssueKind.UnitInPocket)} in pockets" +
                 (later.Count > 0 ? $" [{string.Join("; ", later.Take(6).Select(Describe))}]" : ""));
    }

    public string Summary =>
        $"SMOKE ACCESS SUMMARY levels={_levels} flagged={_flagged} exitsBlocked={_exits} factoriesSealed={_sealed} " +
        $"unitsOnBlockedCells={_blocked}->{_blockedAfter} unitsInPockets={_pockets}->{_pocketsAfter}";
}
