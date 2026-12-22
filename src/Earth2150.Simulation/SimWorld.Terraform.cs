using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;

namespace Earth2150.Simulation;

/// <summary>A flatten or trench order: its cells in work order and the target height of every vertex it changes.</summary>
public sealed class TerraformJob
{
    public required int Id { get; init; }
    public required int Player { get; init; }
    public required WorksKind Kind { get; init; }
    public required IReadOnlyList<(int X, int Y)> Cells { get; init; }
    public required int TicksPerCell { get; init; }
    /// <summary>Cell being worked on (index into <see cref="Cells"/>); equal to the count when done.</summary>
    public int Index { get; internal set; }
    /// <summary>Work on the current cell (builder-ticks, shared by the builders of the order).</summary>
    public int Progress { get; internal set; }
    /// <summary>New height of every vertex the order changes (raw 8.8 units).</summary>
    internal Dictionary<(int X, int Y), int> Targets { get; init; } = new();
}

/// <summary>
/// Terraforming by builders (the original's "Land einebnen" and "Graben"). <see cref="FlattenCommand"/> levels a
/// rectangle to the mean height of its corners; <see cref="DigTrenchCommand"/> lowers a line of cells by
/// <see cref="TrenchDepth"/>, so their banks get too steep for ground units. Builders work cell by cell from a
/// neighbouring cell (Builder.FlatBuildTime / TrenchBuildTime each, shared by the builders of an order); each finished
/// cell rewrites its corner heights in <see cref="Heights"/>, re-derives the ground cost of the cells around it with the
/// level loader's rules (<see cref="TerrainHeights.CellRule"/>) and raises <see cref="TerrainChanged"/> for the renderer.
/// Water, buildings, walls and bridges are left alone (vertices touching them keep their height), and nothing is dug
/// below the water level.
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>Largest flatten area per order (cells per side).</summary>
    public const int MaxFlattenSize = 8;
    /// <summary>Depth of a trench (raw 8.8 height units: 1.25 cells, steeper than <see cref="TerrainHeights.BlockedSlope"/>).</summary>
    public const int TrenchDepth = 320;

    private readonly SortedDictionary<int, TerraformJob> _terraformJobs = new();
    /// <summary>The trench orders of <see cref="_terraformJobs"/> in id order, so that a read does not enumerate the dictionary (derived: not in the snapshot or the state hash).</summary>
    private readonly List<TerraformJob> _trenchJobs = [];
    private readonly HashSet<(int X, int Y)> _trenchCells = [];
    /// <summary>Cells whose ground cost a finished terraform cell re-derived (y * width + x): carried in world snapshots.</summary>
    private readonly SortedSet<int> _rederivedCells = [];

    /// <summary>Terrain heights for flatten and trench orders (set by the level loader); null = no terraforming.</summary>
    public TerrainHeights? Heights { get; set; }

    /// <summary>Flatten and trench orders in progress.</summary>
    public IEnumerable<TerraformJob> TerraformJobs => _terraformJobs.Values;

    // ---------------------------------------------------------------- planning

    /// <summary>
    /// Levelling the rectangle between two corner cells (at most <see cref="MaxFlattenSize"/> per side, measured from
    /// <paramref name="from"/>): every dry cell without buildings or works, levelled to the mean of their corners.
    /// <paramref name="known"/>: as for <see cref="PlanWall"/>.
    /// </summary>
    public WorksPlan PlanFlatten(int player, (int X, int Y) from, (int X, int Y) to, SiteKnowledge? known = null)
    {
        if (Heights == null)
            return new WorksPlan(WorksKind.Flatten, [], 0, "no terrain");
        int x1 = from.X + System.Math.Clamp(to.X - from.X, 1 - MaxFlattenSize, MaxFlattenSize - 1);
        int y1 = from.Y + System.Math.Clamp(to.Y - from.Y, 1 - MaxFlattenSize, MaxFlattenSize - 1);
        var cells = new List<(int X, int Y)>();
        for (var y = System.Math.Min(from.Y, y1); y <= System.Math.Max(from.Y, y1); y++)
        {
            for (var x = System.Math.Min(from.X, x1); x <= System.Math.Max(from.X, x1); x++)
                cells.Add((x, y));
        }

        var open = cells.Where(c => CanTerraform(c.X, c.Y, known)).ToHashSet();
        var target = FlattenHeight(open);
        // Levelling must not sink a corner under its water level.
        var pieces = cells.Select(c => new WorksPiece("FLATTEN", c.X, c.Y, 0,
            open.Contains(c) && Corners(c).All(v => !ChangeableVertex(v, known) || Heights.WaterAt(v.X, v.Y) <= target))).ToList();
        return new WorksPlan(WorksKind.Flatten, pieces, 0, pieces.Any(p => p.Valid) ? null : BlockedLine(pieces, known));
    }

    /// <summary>
    /// A trench along a straight line: every open cell that is not a trench yet and stays above the water. <paramref name="known"/>: as
    /// for <see cref="PlanWall"/>.
    /// </summary>
    public WorksPlan PlanTrench(int player, (int X, int Y) from, (int X, int Y) to, SiteKnowledge? known = null)
    {
        if (Heights == null)
            return new WorksPlan(WorksKind.Trench, [], 0, "no terrain");
        var pieces = WorksLine(from, to, axisOnly: false, MaxWorksLength)
            .Select(c => new WorksPiece("TRENCH", c.X, c.Y, 0, CanTerraform(c.X, c.Y, known) && !HasTrench(c, known) &&
                                                               Corners(c).All(v => Heights[v.X, v.Y] - TrenchDepth >= System.Math.Max(Heights.WaterAt(v.X, v.Y), 0))))
            .ToList();
        return new WorksPlan(WorksKind.Trench, pieces, 0, pieces.Any(p => p.Valid) ? null : BlockedLine(pieces, known));
    }

    /// <summary>Dry, inside the map (not its edge row), without buildings, walls or bridges.</summary>
    private bool CanTerraform(int x, int y, SiteKnowledge? known) =>
        Heights != null && x >= 1 && y >= 1 && x < Nav.Width - 1 && y < Nav.Height - 1 && !Unexplored(x, y, known) &&
        !SiteNav(SurfaceLayer, known).IsOccupied(x, y) && !HasWorks(x, y, known) && Corners((x, y)).All(v => !Heights.IsWet(v.X, v.Y));

    /// <summary>
    /// A vertex may move unless a cell around it holds a building, wall or bridge (they keep their ground). A cell the player never
    /// explored (<paramref name="known"/>) holds none that the player knows of: it does not freeze the vertex, so that the water check
    /// of <see cref="PlanFlatten"/> still applies to it (the target height may still differ from the order's, which levels the
    /// unexplored cells too: next to the mist the preview is a guess either way, see <see cref="SiteKnowledge"/>).
    /// </summary>
    private bool ChangeableVertex((int X, int Y) v) => ChangeableVertex(v, null);

    private bool ChangeableVertex((int X, int Y) v, SiteKnowledge? known)
    {
        var nav = SiteNav(SurfaceLayer, known);
        for (var dy = -1; dy <= 0; dy++)
        {
            for (var dx = -1; dx <= 0; dx++)
            {
                int x = v.X + dx, y = v.Y + dy;
                if (!Unexplored(x, y, known) && (nav.IsOccupied(x, y) || HasWorks(x, y, known)))
                    return false;
            }
        }

        return true;
    }

    private static IEnumerable<(int X, int Y)> Corners((int X, int Y) cell) =>
        [(cell.X, cell.Y), (cell.X + 1, cell.Y), (cell.X, cell.Y + 1), (cell.X + 1, cell.Y + 1)];

    /// <summary>Mean height of the corners of the cells (each vertex once).</summary>
    private int FlattenHeight(IEnumerable<(int X, int Y)> cells)
    {
        var vertices = cells.SelectMany(Corners).Distinct().ToList();
        return vertices.Count == 0 || Heights == null ? 0 : (int)(vertices.Sum(v => (long)Heights[v.X, v.Y]) / vertices.Count);
    }

    // ---------------------------------------------------------------- orders

    private void ApplyTerraform(Command command)
    {
        var (player, ids, from, to, queue, flatten) = command switch
        {
            FlattenCommand f => (f.Player, f.BuilderIds, f.From, f.To, f.Queue, true),
            DigTrenchCommand t => (t.Player, t.BuilderIds, t.From, t.To, t.Queue, false),
            _ => throw new ArgumentException(command.ToString()),
        };
        var builders = OwnedUnits(player, ids).Where(u => u.Stats is { CanBuild: true, Builder: not null }).ToList();
        if (builders.Count == 0)
        {
            Reject(player, "no builder");
            return;
        }

        var plan = flatten ? PlanFlatten(player, from, to) : PlanTrench(player, from, to);
        if (plan.Problem != null || Heights == null)
        {
            Reject(player, plan.Problem ?? "no terrain");
            return;
        }

        var cells = plan.Pieces.Where(p => p.Valid).Select(p => (p.X, p.Y)).ToList();
        var targets = new Dictionary<(int X, int Y), int>();
        var level = FlattenHeight(cells);
        foreach (var vertex in cells.SelectMany(Corners).Distinct().Where(ChangeableVertex))
            targets[vertex] = flatten ? level : Heights[vertex.X, vertex.Y] - TrenchDepth;
        if (!flatten)
            _trenchCells.UnionWith(cells);

        var stats = builders[0].Stats.Builder!;
        var job = new TerraformJob
        {
            Id = _nextWorksJobId++, Player = player, Kind = plan.Kind, Cells = cells, Targets = targets,
            TicksPerCell = System.Math.Max(flatten ? stats.FlattenTicks : stats.TrenchTicks, 1),
        };
        if (_terraformJobs.TryGetValue(job.Id, out var replaced) && replaced.Kind == WorksKind.Trench)
            _trenchJobs.Remove(replaced); // only a malformed save reuses an id; the derived list must not keep the old job
        _terraformJobs[job.Id] = job;
        if (job.Kind == WorksKind.Trench)
            _trenchJobs.Add(job); // ids rise, so the list stays in id order
        foreach (var builder in builders)
        {
            if (queue && _builderJobs.TryGetValue(builder.Id, out var queued) && queued.Count > 0)
            {
                queued.Add(job.Id);
                continue;
            }

            builder.AttackOrderTargetId = 0;
            builder.AttackMoving = false;
            _builderJobs[builder.Id] = [job.Id];
            AssignNextSite(builder);
        }
    }

    // ---------------------------------------------------------------- tick

    /// <summary>
    /// A builder on a flatten or trench order: walks next to the current cell (or onto it), works it, and moves on to the
    /// next one; unreachable cells are skipped. Any other order given to the builder ends its works queue.
    /// </summary>
    private void UpdateTerraformBuilder(Unit builder, TerraformJob job)
    {
        if (!builder.IsAlive || builder.Order != UnitOrder.Terraform)
        {
            _builderJobs.Remove(builder.Id);
            return;
        }

        if (builder.BuildArm != BuildArmPhase.Down)
            return; // its crane goes down first (SimWorld.BuildArm)

        if (job.Index >= job.Cells.Count)
        {
            AssignNextSite(builder);
            return;
        }

        var cell = job.Cells[job.Index];
        var (bx, by) = builder.Position.Cell;
        // Builders reach two cells (the original's reach for trenches; for flattening it is the eight neighbours, not aligned
        // yet). Trench diggers keep off the line, so they never end up in the trench or on its banks.
        var trench = job.Kind == WorksKind.Trench;
        var near = builder.Layer == SurfaceLayer && !(trench && job.Cells.Contains((bx, by))) &&
                   System.Math.Max(System.Math.Abs(bx - cell.X), System.Math.Abs(by - cell.Y)) <= 2;
        if (near)
        {
            builder.Path.Clear();
            if (builder.StepActive)
                return; // it finishes its last segment (a stop at the centre) and works once at rest
            if ((bx, by) != cell)
                builder.Heading = BinaryAngle.Atan2(Fix.FromInt(cell.Y - by), Fix.FromInt(cell.X - bx));
            MarkWorked(builder, UnitOrder.Terraform);
            if (++job.Progress < job.TicksPerCell)
                return;
            TerraformCell(job, cell);
            job.Index++;
            job.Progress = 0;
        }
        else if (builder.Path.Count == 0)
        {
            PlanPath(builder, trench ? TrenchStandCell(builder, job, cell) : cell, SurfaceLayer);
            if (builder.Path.Count == 0)
            {
                job.Index++; // no way there: skip the cell
                job.Progress = 0;
            }
        }
    }

    /// <summary>
    /// Where a trench digger stands: two cells from the cell to dig and not next to any cell of the trench (those become
    /// steep banks), the one closest to the builder.
    /// </summary>
    private (int X, int Y) TrenchStandCell(Unit builder, TerraformJob job, (int X, int Y) cell)
    {
        (int X, int Y) best = cell;
        var bestDistance = Fix.MaxValue;
        for (var dy = -2; dy <= 2; dy++)
        {
            for (var dx = -2; dx <= 2; dx++)
            {
                (int X, int Y) stand = (cell.X + dx, cell.Y + dy);
                if (System.Math.Max(System.Math.Abs(dx), System.Math.Abs(dy)) != 2 || !Nav.IsPassable(stand.X, stand.Y, builder.Stats.Movement) ||
                    job.Cells.Any(c => System.Math.Max(System.Math.Abs(c.X - stand.X), System.Math.Abs(c.Y - stand.Y)) <= 1))
                    continue;
                var distance = (FixVec2.CellCenter(stand.X, stand.Y) - builder.Position).LengthSquared;
                if (distance < bestDistance)
                {
                    best = stand;
                    bestDistance = distance;
                }
            }
        }

        return best;
    }

    /// <summary>Gives one finished cell its new corner heights and re-derives the ground cost around it.</summary>
    private void TerraformCell(TerraformJob job, (int X, int Y) cell)
    {
        if (Heights == null)
            return;
        foreach (var v in Corners(cell))
        {
            if (job.Targets.TryGetValue(v, out var target) && ChangeableVertex(v))
                Heights.Set(v.X, v.Y, job.Kind == WorksKind.Trench ? System.Math.Min(Heights[v.X, v.Y], target) : target);
        }

        var blocked = new List<(int X, int Y)>();
        for (var y = cell.Y - 1; y <= cell.Y + 1; y++)
        {
            for (var x = cell.X - 1; x <= cell.X + 1; x++)
            {
                if (!Nav.InBounds(x, y) || Nav.IsDeck(x, y)) // a deck (a level's or a built bridge's) keeps its forced cost
                    continue;
                var (cost, wet) = Heights.CellRule(x, y);
                if (wet)
                    continue; // water (and bridges over it) never change here: only dry vertices move
                // The original bakes the cells again after levelling and trenching (0x6ABD00 gives the classes from the terrain: a
                // slope of 94 or more turns soil into class 7; docs/roadmap/simulation.md "Levelling paints material 3 ... re-baked
                // like any terrain change"); the port derives only the soil and slope class again, which the movement delays read.
                RederiveClass(Heights, x, y);
                if (cost == NavGrid.Blocked && Nav.TerrainCost(x, y) != NavGrid.Blocked)
                    blocked.Add((x, y));
                Nav.SetTerrainCost(x, y, cost);
                _rederivedCells.Add(y * Nav.Width + x);
            }
        }

        if (blocked.Count > 0)
            ReplanThrough(blocked);
        _events.Add(new TerrainChanged(Tick, cell.X, cell.Y, cell.X + 1, cell.Y + 1));
    }

    /// <summary>
    /// Drops finished orders and those no builder works on any more (all lost or given other orders); an abandoned
    /// trench gives its undug cells back.
    /// </summary>
    private void PruneTerraformJobs()
    {
        List<int>? gone = null;
        foreach (var (id, job) in _terraformJobs)
        {
            if (job.Index < job.Cells.Count && _builderJobs.Values.Any(queue => queue.Contains(id)))
                continue;
            if (job.Kind == WorksKind.Trench)
                _trenchCells.ExceptWith(job.Cells.Skip(job.Index));
            (gone ??= []).Add(id);
        }

        foreach (var id in gone ?? [])
        {
            if (_terraformJobs.Remove(id, out var job) && job.Kind == WorksKind.Trench)
                _trenchJobs.Remove(job);
        }
    }

    /// <summary>Fills <see cref="_trenchJobs"/> from <see cref="_terraformJobs"/> (a snapshot load).</summary>
    private void RebuildTrenchJobs()
    {
        _trenchJobs.Clear();
        foreach (var job in _terraformJobs.Values)
        {
            if (job.Kind == WorksKind.Trench)
                _trenchJobs.Add(job);
        }
    }

    /// <summary>Terraform state for <see cref="StateHash"/>.</summary>
    private long TerraformHash()
    {
        var hash = Heights?.Revision ?? 0;
        foreach (var job in _terraformJobs.Values)
            hash = hash * 31 + job.Id * 1009 + job.Index * 7 + job.Progress;
        return hash;
    }
}
