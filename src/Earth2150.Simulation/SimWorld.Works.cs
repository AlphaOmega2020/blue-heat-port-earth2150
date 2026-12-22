using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;

namespace Earth2150.Simulation;

/// <summary>One cell of a planned wall, bridge or laser fence.</summary>
/// <param name="Heading">Binary angle of the piece: bridge ends face outwards, bridge spans towards their railing.</param>
/// <param name="Valid">The cell can take the piece (invalid wall cells are skipped; bridges and fences need all).</param>
/// <param name="Existing">An own laser-fence tower already standing on the cell, reused instead of a new one (0 = none).</param>
public sealed record WorksPiece(string Blueprint, int X, int Y, int Heading, bool Valid, int Existing = 0);

/// <summary>
/// Builder works planned between two cells: the pieces in build order, the price of the new ones, and why it can't be
/// built if so (a <see cref="CommandRejected"/> reason, or "unexplored" in a preview). A pure function of the current state; the HUD's
/// preview may be planned by what its player knows of the map (<see cref="SiteKnowledge"/>) and then differ from the command.
/// </summary>
public sealed record WorksPlan(WorksKind Kind, IReadOnlyList<WorksPiece> Pieces, int Cost, string? Problem)
{
    public bool CanBuild => Problem == null;
}

/// <summary>The pieces of one wall, bridge or fence order (unit ids, build order).</summary>
public sealed class WorksJob
{
    public required int Id { get; init; }
    public required int Player { get; init; }
    public required WorksKind Kind { get; init; }
    internal List<int> SitesInternal { get; } = [];
    public IReadOnlyList<int> Sites => SitesInternal;
}

/// <summary>Two linked laser-fence towers. While both stand finished, the beam blocks <see cref="Cells"/>.</summary>
public sealed class LaserLink
{
    public required int TowerA { get; init; }
    public required int TowerB { get; init; }
    /// <summary>Cells between the towers (towers excluded).</summary>
    public required IReadOnlyList<(int X, int Y)> Cells { get; init; }
    public bool Active { get; internal set; }
}

/// <summary>
/// Builder works: wall lines (ED/UCS segments, LC laser fences) and bridges. Pieces are ordinary construction sites
/// worked through in order by the ordering builders (or self-assembling without builders). Walls only block their cell
/// once built; a finished bridge piece makes its water cell passable for ground units until it is destroyed; a laser
/// beam blocks the cells between two finished linked towers. Updated right after construction each tick. LC's fences are
/// planned here as the original lays them out (<see cref="PlanDeliveredFence"/>) and brought post by post by the building
/// transporter (SimWorld.LcDelivery).
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>Longest wall or fence line per order (cells).</summary>
    public const int MaxWorksLength = 32;
    /// <summary>Longest bridge per order (cells, both ends included).</summary>
    public const int MaxBridgeLength = 32;
    /// <summary>
    /// Longest laser beam (squared cells): linked LCLASERWALL posts in the original levels are at most 5 cells apart
    /// ((5,0), (4,2), (3,3)), so fence orders put a post at least every 5 straight or 3 diagonal cells.
    /// </summary>
    public const int MaxLaserSpanSquared = 25;

    private readonly List<WorksJob> _worksJobs = [];
    private readonly Dictionary<int, WorksJob> _worksJobBySite = new();
    /// <summary>Builder id → the jobs it works through, current first (queued orders follow).</summary>
    private readonly Dictionary<int, List<int>> _builderJobs = new();
    /// <summary>Wall and bridge pieces (sites included) by cell.</summary>
    private readonly Dictionary<(int X, int Y), int> _worksCells = new();
    /// <summary>Finished bridge pieces → their cell and its ground cost before the bridge.</summary>
    private readonly Dictionary<int, (int X, int Y, byte Cost)> _bridgeDecks = new();
    private readonly List<LaserLink> _laserLinks = [];
    private int _nextWorksJobId = 1;

    public IReadOnlyList<LaserLink> LaserLinks => _laserLinks;

    /// <summary>Counts the laser links switching on or off, for the presentation; not part of the state hash or the snapshots.</summary>
    public int LaserLinksVersion { get; private set; }

    /// <summary>The order a wall or bridge piece belongs to (for presentation: whole bridges share one deck height).</summary>
    public WorksJob? WorksJobOf(int pieceId) => _worksJobBySite.GetValueOrDefault(pieceId);

    /// <summary>Wall segment or bridge piece (finished or under construction) on a cell, or null.</summary>
    public Unit? WorksAt(int x, int y) => _worksCells.TryGetValue((x, y), out var id) ? Find(id) : null;

    // ---------------------------------------------------------------- planning

    /// <summary>
    /// Cells of a straight line from <paramref name="from"/> towards <paramref name="to"/>, snapped to the nearest of the
    /// 8 directions (to x or y with <paramref name="axisOnly"/>) and cut to <paramref name="maxLength"/> cells.
    /// </summary>
    public static List<(int X, int Y)> WorksLine((int X, int Y) from, (int X, int Y) to, bool axisOnly, int maxLength)
    {
        int dx = to.X - from.X, dy = to.Y - from.Y;
        int ax = System.Math.Abs(dx), ay = System.Math.Abs(dy);
        int sx = System.Math.Sign(dx), sy = System.Math.Sign(dy), steps;
        if (axisOnly ? ax >= ay : 12 * ay <= 5 * ax) // within 22.5° of the x axis (tan 22.5° ≈ 5/12)
        {
            sy = 0;
            steps = ax;
        }
        else if (axisOnly || 12 * ax <= 5 * ay)
        {
            sx = 0;
            steps = ay;
        }
        else
        {
            steps = System.Math.Max(ax, ay);
        }

        steps = System.Math.Clamp(steps, 0, System.Math.Max(maxLength - 1, 0));
        var cells = new List<(int X, int Y)>(steps + 1);
        for (var i = 0; i <= steps; i++)
            cells.Add((from.X + sx * i, from.Y + sy * i));
        return cells;
    }

    /// <summary>
    /// A wall line of <paramref name="blueprint"/> (a wall segment, or LCLASERWALL for a laser fence). Wall cells must be
    /// open ground; blocked cells are skipped. Fence posts must all be placeable (or be own posts, which are reused). With
    /// <paramref name="known"/> (the line's preview) the plan is what that player's knowledge of the map gives, and land never
    /// explored takes no piece; orders are planned without it.
    /// </summary>
    public WorksPlan PlanWall(int player, (int X, int Y) from, (int X, int Y) to, string blueprint, SiteKnowledge? known = null)
    {
        var stats = Resolve(blueprint);
        if (stats.Works == WorksKind.LaserWall)
        {
            return stats.Structure?.DeliveredBy != null
                ? PlanDeliveredFence(player, from, to, blueprint, stats, known)
                : PlanLaserFence(player, from, to, blueprint, stats, known);
        }

        if (stats.Works != WorksKind.Wall)
            return new WorksPlan(WorksKind.Wall, [], 0, "not a wall");

        var pieces = WorksLine(from, to, axisOnly: false, MaxWorksLength)
            .Select(c => new WorksPiece(blueprint, c.X, c.Y, 0, IsOpenGround(c.X, c.Y, known)))
            .ToList();
        var count = pieces.Count(p => p.Valid);
        var problem = count == 0 ? BlockedLine(pieces, known) : RequirementProblem(player, blueprint, stats);
        return new WorksPlan(WorksKind.Wall, pieces, count * stats.Cost, problem);
    }

    private WorksPlan PlanLaserFence(int player, (int X, int Y) from, (int X, int Y) to, string blueprint, UnitStats stats, SiteKnowledge? known)
    {
        var line = WorksLine(from, to, axisOnly: false, MaxWorksLength);
        var last = line.Count - 1;
        var stepSquared = last == 0 ? 1 : (line[1].X - line[0].X) * (line[1].X - line[0].X) + (line[1].Y - line[0].Y) * (line[1].Y - line[0].Y);
        var maxSteps = 1;
        while ((maxSteps + 1) * (maxSteps + 1) * stepSquared <= MaxLaserSpanSquared)
            maxSteps++;

        // Posts at both ends and evenly in between, so that no beam exceeds the original maximum.
        var spans = (last + maxSteps - 1) / maxSteps;
        var pieces = new List<WorksPiece>();
        var cost = 0;
        for (var j = 0; j <= spans; j++)
        {
            var (x, y) = line[spans == 0 ? 0 : j * last / spans];
            if (Nav.InBounds(x, y) && FindStructureAt(x, y) is { Stats.Works: WorksKind.LaserWall } own && own.Owner == player)
            {
                pieces.Add(new WorksPiece(blueprint, x, y, 0, true, own.Id));
                continue;
            }

            var valid = IsOpenGround(x, y, known);
            pieces.Add(new WorksPiece(blueprint, x, y, 0, valid));
            cost += stats.Cost;
        }

        var problem = pieces.Any(p => !p.Valid) ? BlockedLine(pieces, known) : RequirementProblem(player, blueprint, stats);
        return new WorksPlan(WorksKind.LaserWall, pieces, cost, problem);
    }

    /// <summary>Distance between laser fence posts in a delivered fence's line (cells, the longer axis plus half the shorter).</summary>
    public const int DeliveredFenceSpacing = 4;

    /// <summary>
    /// The posts of an LC laser fence brought by the building transporter, as the original lays them out (command 0x125,
    /// 0x471870 → 0x43FBE0, 0x43FAE0): along <see cref="FenceLine"/>, the first open cell at least
    /// <see cref="DeliveredFenceSpacing"/> from cell (0, 0) (where the original starts counting), then every open cell
    /// at least that far from the post before (the longer axis plus half the shorter, in whole cells), and the line's
    /// last cell when it is open. Cells that can't take a post are skipped, not refused (0x43FC90, see
    /// <see cref="FenceCellOpen(int, int)"/>); posts too far apart for a beam simply stay unlinked (see
    /// LinkDeliveredPost). The line is cut to <see cref="MaxWorksLength"/> cells [port].
    /// </summary>
    private WorksPlan PlanDeliveredFence(int player, (int X, int Y) from, (int X, int Y) to, string blueprint, UnitStats stats, SiteKnowledge? known)
    {
        int dx = to.X - from.X, dy = to.Y - from.Y, longest = System.Math.Max(System.Math.Abs(dx), System.Math.Abs(dy));
        if (longest > MaxWorksLength - 1)
            to = (from.X + dx * (MaxWorksLength - 1) / longest, from.Y + dy * (MaxWorksLength - 1) / longest);

        var line = FenceLine(from, to);
        var open = OpenBuildingCells(SurfaceLayer, _openCells, known);
        var taken = TakenServiceCells(SurfaceLayer, System.Math.Min(from.X, to.X), System.Math.Min(from.Y, to.Y), System.Math.Max(from.X, to.X),
            System.Math.Max(from.Y, to.Y), _takenCells, known);
        var pieces = new List<WorksPiece>();
        var previous = (X: 0, Y: 0);
        for (var i = 0; i < line.Count; i++)
        {
            var (x, y) = line[i];
            if (!FenceCellOpen(x, y, open, taken, known))
                continue;
            int ax = System.Math.Abs(x - previous.X), ay = System.Math.Abs(y - previous.Y);
            if (i < line.Count - 1 && System.Math.Max(ax, ay) + System.Math.Min(ax, ay) / 2 < DeliveredFenceSpacing)
                continue;
            pieces.Add(new WorksPiece(blueprint, x, y, 0, true));
            previous = (x, y);
        }

        var problem = pieces.Count == 0 ? Unexplored(line, known) ? "unexplored" : "site blocked" : RequirementProblem(player, blueprint, stats);
        return new WorksPlan(WorksKind.LaserWall, pieces, pieces.Count * stats.Cost, problem);
    }

    /// <summary>
    /// The original's line for laser fences (0x411EA0 in its first mode): from cell centre to cell centre in 8.8 units,
    /// in steps of half a cell of the length (the longer axis plus half the shorter), each step's cell taken once; where
    /// x and y change together, the cell round the corner comes first (along y when the line is at least as steep as
    /// 45°), so the cells always touch by a side.
    /// </summary>
    public static List<(int X, int Y)> FenceLine((int X, int Y) from, (int X, int Y) to)
    {
        int fx = (from.X << 8) + 128, fy = (from.Y << 8) + 128, ex = (to.X << 8) + 128, ey = (to.Y << 8) + 128;
        int ax = System.Math.Abs(ex - fx), ay = System.Math.Abs(ey - fy);
        var length = System.Math.Max(ax, ay) + System.Math.Min(ax, ay) / 2;
        int stepX = 0, stepY = 0;
        if (length > 0)
        {
            stepX = ((ex - fx) << 7) / length;
            stepY = ((ey - fy) << 7) / length;
        }

        var cells = new List<(int X, int Y)>();
        int cx = from.X, cy = from.Y;
        var first = true;
        for (var left = length / 128 + (length % 128 != 0 ? 1 : 0); ; left--)
        {
            if (left == 0 && !first && cx == to.X && cy == to.Y)
                break;
            int x = fx >> 8, y = fy >> 8;
            if (first || x != cx || y != cy)
            {
                if (x != cx && y != cy)
                {
                    if (System.Math.Abs(stepX) <= System.Math.Abs(stepY))
                        cy += stepY <= 0 ? -1 : 1;
                    else
                        cx += stepX <= 0 ? -1 : 1;
                    cells.Add((cx, cy));
                }

                cells.Add((x, y));
                (cx, cy) = (x, y);
                first = false;
            }

            if (left == 0)
                break;
            fx += stepX;
            fy += stepY;
        }

        return cells;
    }

    /// <summary>
    /// A cell that can take a laser fence post (0x43FC90 as the player's fence command calls it, mode 2): dry passable
    /// ground with nothing on it, neither a unit nor a building the grid lets units onto (a finished tunnel entrance, a
    /// teleporter's pad), and not the exit, landing pad or loading point of a building nearby (0x42A240, see
    /// <see cref="TakenServiceCells(int, int, int, int, int, List{ValueTuple{int, int}}, SiteKnowledge?)"/>).
    /// </summary>
    private bool FenceCellOpen(int x, int y) =>
        FenceCellOpen(x, y, OpenBuildingCells(SurfaceLayer, _openCells, null), TakenServiceCells(SurfaceLayer, x, y, x, y, _takenCells, null), null);

    private bool FenceCellOpen(int x, int y, List<(int X, int Y)> open, List<(int X, int Y)> taken, SiteKnowledge? known) =>
        IsOpenGround(x, y, known) && !UnitStandsAt(SurfaceLayer, x, y, known) && !Covers(open, (x, y)) && !Covers(taken, (x, y));

    /// <summary>
    /// A bridge from shore cell <paramref name="from"/> to shore cell <paramref name="to"/> along x or y. Both ends must be
    /// dry and free; every cell must be free of buildings and other bridges, and the span must cross water.
    /// Wide bridges add a second lane on the +x/+y side (two rows of pieces, as on the original maps). <paramref name="known"/>:
    /// as for <see cref="PlanWall"/>.
    /// </summary>
    public WorksPlan PlanBridge(int player, (int X, int Y) from, (int X, int Y) to, BridgePieces set, bool wide, SiteKnowledge? known = null)
    {
        var nav = SiteNav(SurfaceLayer, known);
        var line = WorksLine(from, to, axisOnly: true, MaxBridgeLength);
        if (line.Count < 3)
            return new WorksPlan(WorksKind.Bridge, [], 0, "bridge too short");

        var (sx, sy) = (line[1].X - line[0].X, line[1].Y - line[0].Y);
        var (px, py) = sx != 0 ? (0, 1) : (1, 0); // second lane offset
        var lanes = wide ? 2 : 1;
        var pieces = new List<WorksPiece>();
        var crossesWater = false;
        for (var k = 0; k < line.Count; k++)
        {
            var end = k == 0 || k == line.Count - 1;
            var (ox, oy) = k == 0 ? (-sx, -sy) : (sx, sy); // outwards at this end
            for (var lane = 0; lane < lanes; lane++)
            {
                int x = line[k].X + px * lane, y = line[k].Y + py * lane;
                string blueprint;
                int heading;
                if (!wide)
                {
                    blueprint = end ? set.NarrowEnd : set.NarrowSpan;
                    heading = end ? DirectionAngle(ox, oy) : sx != 0 ? DirectionAngle(1, 0) : DirectionAngle(0, -1);
                }
                else if (end)
                {
                    // Facing outwards, the lane on the right takes the right end piece.
                    var side = (lane == 0 ? -1 : 1) * (px * -oy + py * ox);
                    blueprint = side > 0 ? set.WideRightEnd : set.WideLeftEnd;
                    heading = DirectionAngle(ox, oy);
                }
                else
                {
                    // Spans face their railing: the outer side of their lane.
                    blueprint = set.WideSpan;
                    heading = lane == 0 ? DirectionAngle(-px, -py) : DirectionAngle(px, py);
                }

                bool valid;
                if (!nav.InBounds(x, y) || Unexplored(x, y, known) || nav.IsOccupied(x, y) || HasWorks(x, y, known))
                    valid = false;
                else if (end)
                    valid = !nav.IsWater(x, y);
                else
                    valid = !(nav.IsWater(x, y) && nav.IsPassable(x, y)); // water that ground units can cross is bridged already

                crossesWater |= !end && nav.IsWater(x, y);
                pieces.Add(new WorksPiece(blueprint, x, y, heading, valid));
            }
        }

        var cost = pieces.Sum(p => Resolve(p.Blueprint).Cost);
        string? problem = pieces.Any(p => !p.Valid) ? BlockedLine(pieces, known)
            : !crossesWater ? "bridge needs water"
            : pieces.Select(p => p.Blueprint).Distinct().Select(b => RequirementProblem(player, b, Resolve(b))).FirstOrDefault(r => r != null);
        return new WorksPlan(WorksKind.Bridge, pieces, cost, problem);
    }

    /// <summary>Binary angle of a unit direction on the grid (0 east, clockwise: 16384 south).</summary>
    private static int DirectionAngle(int dx, int dy) => (dx, dy) switch
    {
        (> 0, 0) => 0,
        (0, > 0) => 16384,
        (< 0, 0) => 32768,
        _ => 49152,
    };

    /// <summary>Dry, passable ground without buildings, walls or bridges.</summary>
    private bool IsOpenGround(int x, int y, SiteKnowledge? known)
    {
        var nav = SiteNav(SurfaceLayer, known);
        return nav.InBounds(x, y) && !Unexplored(x, y, known) && !nav.IsWater(x, y) && nav.IsPassable(x, y) && !HasWorks(x, y, known);
    }

    private string? RequirementProblem(int player, string blueprint, UnitStats stats)
    {
        if (!MeetsRequirements(player, stats.RequiredResearch))
            return "research required";
        // Missions may forbid building types (EnableBuilding), e.g. the LC laser fence.
        if (stats.Structure != null && _scripting != null && !_scripting.Player(player).IsBuildingEnabled(blueprint.Split('#')[0].Trim()))
            return "building not allowed";
        return null;
    }

    private Unit? FindStructureAt(int x, int y)
    {
        foreach (var unit in _units)
        {
            if (unit.IsAlive && unit.IsStructure && unit.Footprint.Contains((x, y)))
                return unit;
        }

        return null;
    }

    // ---------------------------------------------------------------- orders

    private void ApplyWorks(Command command)
    {
        switch (command)
        {
            case BuildWallCommand wall:
            {
                var builders = OwnedUnits(wall.Player, wall.BuilderIds).Where(u => u.Stats.CanBuild).ToList();
                var blueprint = wall.Blueprint ?? builders.Select(b => b.Stats.Builder?.Wall).FirstOrDefault(w => w != null);
                if (blueprint == null)
                    Reject(wall.Player, "not a wall");
                else if (Resolve(blueprint) is { Works: WorksKind.LaserWall, Structure.DeliveredBy: { } carrier } fence)
                    OrderFence(wall.Player, PlanWall(wall.Player, wall.From, wall.To, blueprint), fence, carrier); // SimWorld.LcDelivery
                else
                    StartWorks(wall.Player, PlanWall(wall.Player, wall.From, wall.To, blueprint), builders, wall.Queue);
                break;
            }

            case BuildBridgeCommand bridge:
            {
                var builders = OwnedUnits(bridge.Player, bridge.BuilderIds).Where(u => u.Stats.CanBuild).ToList();
                if (builders.Select(b => b.Stats.Builder?.Bridge).FirstOrDefault(s => s != null) is not { } set)
                    Reject(bridge.Player, "no bridge builder");
                else
                    StartWorks(bridge.Player, PlanBridge(bridge.Player, bridge.From, bridge.To, set, bridge.Wide), builders, bridge.Queue);
                break;
            }

            case FlattenCommand or DigTrenchCommand:
                ApplyTerraform(command);
                break;
        }
    }

    /// <summary>
    /// Pays for a plan and places its pieces as construction sites; builders start with the first one, or with
    /// <paramref name="queue"/> once their current works orders are done.
    /// </summary>
    private void StartWorks(int player, WorksPlan plan, List<Unit> builders, bool queue)
    {
        if (plan.Problem != null)
        {
            Reject(player, plan.Problem);
            return;
        }

        var state = Player(player);
        if (state.Money < plan.Cost)
        {
            Reject(player, "not enough credits");
            return;
        }

        state.Money -= plan.Cost;
        var job = new WorksJob { Id = _nextWorksJobId++, Player = player, Kind = plan.Kind };
        _worksJobs.Add(job);
        Unit? previousPost = null;
        foreach (var piece in plan.Pieces)
        {
            if (!piece.Valid)
                continue;

            if (piece.Existing == 0 || Find(piece.Existing) is not { } site)
            {
                var stats = Resolve(piece.Blueprint);
                if (plan.Kind == WorksKind.LaserWall)
                {
                    // Fence posts are buildings: they occupy their cell from the start, like other sites.
                    site = SpawnStructure(piece.Blueprint, player, (piece.X, piece.Y), piece.Heading, stats, [(piece.X, piece.Y)]);
                    ClearCells([(piece.X, piece.Y)]);
                }
                else
                {
                    site = SpawnUnit(piece.Blueprint, player, FixVec2.CellCenter(piece.X, piece.Y), piece.Heading, stats);
                    _worksCells[(piece.X, piece.Y)] = site.Id;
                }

                site.UnderConstruction = true;
                site.BuildProgress = Fix.Zero;
                site.Hp = System.Math.Max(1, stats.MaxHp * ConstructionStartHpPercent / 100);
                // Works ordered without builders (scripts, LC fences under the legacy rules) assemble themselves.
                site.SelfBuild = builders.Count == 0;
                // A fence post is a building (the original places it through slot +52) and levels the ground under it like any other
                // site (SimWorld.SiteGround), as the post an LC transporter delivers does; walls and bridges are other classes there.
                if (plan.Kind == WorksKind.LaserWall)
                    PrepareSiteGround(site);
                job.SitesInternal.Add(site.Id);
                _worksJobBySite[site.Id] = job;
                _events.Add(new ConstructionStarted(Tick, site.Id));
            }

            if (plan.Kind == WorksKind.LaserWall)
            {
                if (previousPost != null)
                    LinkLaserTowers(previousPost.Id, site.Id);
                previousPost = site;
            }
        }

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

    /// <summary>
    /// Sends a builder to the first unfinished piece of its current order (moving on to queued orders as they are
    /// done), or releases it when all are done.
    /// </summary>
    private void AssignNextSite(Unit builder)
    {
        LowerBuildArm(builder); // also between two pieces of a wall, as in the original (SimWorld.BuildArm)
        while (_builderJobs.TryGetValue(builder.Id, out var jobs) && jobs.Count > 0)
        {
            if (_terraformJobs.TryGetValue(jobs[0], out var terraform) && terraform.Index < terraform.Cells.Count)
            {
                // Flatten / trench: the builder works the ground (see UpdateTerraformBuilder).
                builder.BuildTargetId = 0;
                builder.Order = UnitOrder.Terraform;
                builder.Path.Clear();
                return;
            }

            var job = _worksJobs.FirstOrDefault(j => j.Id == jobs[0]);
            foreach (var id in job?.SitesInternal ?? [])
            {
                // A piece whose owner changed in place (only a direct SimWorld.Capture can do it) is no longer the builder's to
                // work on (UpdateConstruction sends the builder away from it): the job goes on with the next piece.
                if (Find(id) is not { IsAlive: true, UnderConstruction: true } site || site.Owner != builder.Owner)
                    continue;
                builder.BuildTargetId = site.Id;
                builder.Order = UnitOrder.Build;
                PlanPath(builder, WorkCell(builder, site), SurfaceLayer);
                return;
            }

            jobs.RemoveAt(0);
        }

        _builderJobs.Remove(builder.Id);
        builder.Order = UnitOrder.Idle;
        builder.Path.Clear();
    }

    // ---------------------------------------------------------------- laser fences

    /// <summary>
    /// Links two laser-fence towers (level setup or fence orders). The beam blocks the cells between them for every
    /// unit except aircraft while both towers stand finished; it has no hit points of its own (WLASER has HP 0), so it
    /// goes down with either tower.
    /// </summary>
    public void LinkLaserTowers(int towerA, int towerB)
    {
        if (towerA == towerB || Find(towerA) is not { Stats.Works: WorksKind.LaserWall } a || Find(towerB) is not { Stats.Works: WorksKind.LaserWall } b)
            return;
        if (_laserLinks.Any(l => (l.TowerA == towerA && l.TowerB == towerB) || (l.TowerA == towerB && l.TowerB == towerA)))
            return;
        var (first, second) = a.Id < b.Id ? (a, b) : (b, a);
        _laserLinks.Add(new LaserLink { TowerA = first.Id, TowerB = second.Id, Cells = BeamCells(first.Position.Cell, second.Position.Cell) });
    }

    /// <summary>
    /// A delivered laser fence post that touched down links up with the post standing on one of its neighbours' cells
    /// (0x42D920 → 0x42D6A0): a post of its own side or an ally's that is down itself, while each has fewer than two beams,
    /// they are at most 5 cells apart (twice the longer axis plus the shorter at most 10: the original's 1280 in 8.8 units)
    /// and none of the cells between is the exit, landing pad or loading point of a building nearby (0x42DAB0 asks
    /// 0x42A240 for each cell of the line 0x4123E0 but its ends). Units on those cells do not keep the beam off: it pushes
    /// them aside when it comes on (UpdateLaserBeams). A post that comes down later links up with the earlier one; a link
    /// refused now is not tried again.
    /// </summary>
    private void LinkDeliveredPost(Unit post, (int X, int Y) neighbour)
    {
        if (neighbour == NoFencePost || !Nav.InBounds(neighbour.X, neighbour.Y) ||
            FindStructureAt(neighbour.X, neighbour.Y) is not { Stats.Works: WorksKind.LaserWall, InDelivery: false } other || other.Id == post.Id ||
            (other.Owner != post.Owner && !AreAllied(post.Owner, other.Owner)))
            return;
        int links = 0, otherLinks = 0;
        foreach (var link in _laserLinks)
        {
            if ((link.TowerA == post.Id && link.TowerB == other.Id) || (link.TowerA == other.Id && link.TowerB == post.Id))
                return;
            links += link.TowerA == post.Id || link.TowerB == post.Id ? 1 : 0;
            otherLinks += link.TowerA == other.Id || link.TowerB == other.Id ? 1 : 0;
        }

        var (a, b) = (post.Position.Cell, other.Position.Cell);
        int ax = System.Math.Abs(a.X - b.X), ay = System.Math.Abs(a.Y - b.Y);
        if (links >= 2 || otherLinks >= 2 || 2 * System.Math.Max(ax, ay) + System.Math.Min(ax, ay) > 10)
            return;
        var taken = TakenServiceCells(SurfaceLayer, System.Math.Min(a.X, b.X), System.Math.Min(a.Y, b.Y), System.Math.Max(a.X, b.X),
            System.Math.Max(a.Y, b.Y), _takenCells, null);
        foreach (var cell in BeamCells(a, b))
        {
            if (Covers(taken, cell))
                return;
        }

        LinkLaserTowers(post.Id, other.Id);
    }

    /// <summary>Cells strictly between two cells on a Bresenham line.</summary>
    private static List<(int X, int Y)> BeamCells((int X, int Y) from, (int X, int Y) to)
    {
        var cells = new List<(int X, int Y)>();
        int dx = System.Math.Abs(to.X - from.X), dy = -System.Math.Abs(to.Y - from.Y);
        int sx = System.Math.Sign(to.X - from.X), sy = System.Math.Sign(to.Y - from.Y);
        int error = dx + dy, x = from.X, y = from.Y;
        while (true)
        {
            if ((x, y) != from && (x, y) != to)
                cells.Add((x, y));
            if (x == to.X && y == to.Y)
                break;
            var e2 = 2 * error;
            if (e2 >= dy)
            {
                error += dy;
                x += sx;
            }

            if (e2 <= dx)
            {
                error += dx;
                y += sy;
            }
        }

        return cells;
    }

    // ---------------------------------------------------------------- tick

    private void UpdateWorks()
    {
        if (_worksCells.Count == 0 && _worksJobBySite.Count == 0 && _laserLinks.Count == 0 && _builderJobs.Count == 0 && _terraformJobs.Count == 0)
            return;

        // Pieces finished or lost this tick (id order).
        foreach (var unit in _units)
        {
            switch (unit.Stats.Works)
            {
                case WorksKind.Wall when unit.IsAlive && !unit.UnderConstruction && unit.Footprint.Count == 0:
                {
                    // Finished: the segment now blocks its cell (freed again when it is removed).
                    var cell = unit.Position.Cell;
                    unit.Footprint = [cell];
                    Nav.Occupy(cell.X, cell.Y, true);
                    ClearCells([cell]);
                    break;
                }

                case WorksKind.Bridge when unit.IsAlive && !unit.UnderConstruction && !_bridgeDecks.ContainsKey(unit.Id):
                {
                    var (x, y) = unit.Position.Cell;
                    _bridgeDecks[unit.Id] = (x, y, Nav.TerrainCost(x, y));
                    Nav.SetTerrainCost(x, y, NavGrid.Normal);
                    Nav.SetDeck(x, y, true); // ships cannot pass under it (SimWorld.Naval)
                    break;
                }

                case WorksKind.Bridge when !unit.IsAlive && _bridgeDecks.Remove(unit.Id, out var deck):
                    CollapseBridgePiece(unit, deck);
                    break;
            }

            if (!unit.IsAlive && unit.Stats.Works is WorksKind.Wall or WorksKind.Bridge or WorksKind.LaserWall)
                ForgetPiece(unit);
        }

        // Builders: next piece of their order once the current one is done (unless the player gave another order).
        foreach (var unit in _units)
        {
            if (!_builderJobs.TryGetValue(unit.Id, out var jobs) || jobs.Count == 0)
                continue;
            if (_terraformJobs.TryGetValue(jobs[0], out var terraform))
            {
                UpdateTerraformBuilder(unit, terraform);
                continue;
            }

            var job = _worksJobs.FirstOrDefault(j => j.Id == jobs[0]);
            if (job == null && unit.IsAlive && unit.Order is UnitOrder.Idle or UnitOrder.Build or UnitOrder.Terraform)
            {
                AssignNextSite(unit); // every piece of the current order was lost: on to the next one
                continue;
            }

            var onJob = job != null && job.SitesInternal.Contains(unit.BuildTargetId);
            var target = Find(unit.BuildTargetId);
            if (onJob && unit.Order == UnitOrder.Build && target is { IsAlive: true, UnderConstruction: true })
                continue; // working
            // A piece whose owner changed in place (UpdateConstruction sent the builder away from it) is not stopped mid-piece: the
            // job goes on with the next piece (AssignNextSite skips pieces that are not the builder's).
            if (!unit.IsAlive || !onJob || unit.Order is not (UnitOrder.Idle or UnitOrder.Build) ||
                target is { IsAlive: true, UnderConstruction: true } && target.Owner == unit.Owner)
            {
                _builderJobs.Remove(unit.Id); // another order (or stopped mid-piece)
                continue;
            }

            AssignNextSite(unit);
        }

        PruneTerraformJobs();
        UpdateLaserBeams();
    }

    /// <summary>Laser beams: on while both towers stand finished (their cells blocked), dropped when a tower is gone.</summary>
    private void UpdateLaserBeams()
    {
        for (var i = 0; i < _laserLinks.Count; i++)
        {
            var link = _laserLinks[i];
            var a = Find(link.TowerA);
            var b = Find(link.TowerB);
            var active = a is { IsAlive: true, UnderConstruction: false } && b is { IsAlive: true, UnderConstruction: false };
            if (active != link.Active)
            {
                link.Active = active;
                LaserLinksVersion++;
                foreach (var (x, y) in link.Cells)
                    Nav.Occupy(x, y, active);
                if (active)
                    ClearCells(link.Cells);
            }

            if (a is not { IsAlive: true } || b is not { IsAlive: true })
                _laserLinks.RemoveAt(i--); // a tower is gone for good
        }
    }

    /// <summary>A finished bridge piece was destroyed: its cell reverts, and ground units standing on it are lost.</summary>
    private void CollapseBridgePiece(Unit piece, (int X, int Y, byte Cost) deck)
    {
        Nav.SetTerrainCost(deck.X, deck.Y, deck.Cost);
        Nav.SetDeck(deck.X, deck.Y, false);
        // A dry cell takes the rules of its ground as it is now, not as it was when the bridge was built: levelling under a
        // building beside it may have moved its corners since (SimWorld.SiteGround), and the original bakes the cell again from
        // the terrain when a bridge goes (0x4BDDA0; "Buildings going away" in docs/roadmap/simulation.md).
        if (Heights is { } h && Nav.InBounds(deck.X, deck.Y) && h.CellRule(deck.X, deck.Y) is (var cost, false))
        {
            var changed = RederiveClass(h, deck.X, deck.Y) | Nav.TerrainCost(deck.X, deck.Y) != cost;
            Nav.SetTerrainCost(deck.X, deck.Y, cost);
            if (changed)
                _rederivedCells.Add(deck.Y * Nav.Width + deck.X);
        }

        if (!Nav.IsPassable(deck.X, deck.Y))
        {
            foreach (var unit in _units)
            {
                if (unit.IsAlive && !unit.IsStructure && unit.Stats.Movement == MovementClass.Ground && unit.Position.Cell == (deck.X, deck.Y))
                    unit.Hp = 0;
            }
        }

        ReplanThrough([(deck.X, deck.Y)]);
        _events.Add(new BridgeCollapsed(Tick, piece.Id, deck.X, deck.Y));
    }

    private void ForgetPiece(Unit unit)
    {
        var cell = unit.Position.Cell;
        if (_worksCells.TryGetValue(cell, out var id) && id == unit.Id)
            _worksCells.Remove(cell);
        if (_worksJobBySite.Remove(unit.Id, out var job) && job.SitesInternal.All(s => !_worksJobBySite.ContainsKey(s)))
            _worksJobs.Remove(job);
    }

    /// <summary>
    /// Cells just became blocked: units standing on them step aside to the nearest open cell, and units whose path runs
    /// through them plan a new one.
    /// </summary>
    private void ClearCells(IReadOnlyList<(int X, int Y)> cells)
    {
        var blocked = cells.ToHashSet();
        foreach (var unit in _units)
        {
            if (!unit.IsAlive || unit.IsStructure || unit.Layer != SurfaceLayer || unit.Stats.Movement == MovementClass.Air || !blocked.Contains(unit.Position.Cell))
                continue;
            if (NearestOpenCell(unit, blocked) is { } free)
            {
                PlaceUnit(unit, (free.X, free.Y));
                unit.Path.Clear();
            }
        }

        ReplanThrough(blocked);
    }

    /// <summary>
    /// The nearest cell within 4 the unit can stand on, outside <paramref name="blocked"/>, open ground first (not a
    /// pocket it could not leave, see SimWorld.Access).
    /// </summary>
    private (int X, int Y)? NearestOpenCell(Unit unit, HashSet<(int X, int Y)> blocked)
    {
        var (cx, cy) = unit.Position.Cell;
        (int X, int Y)? passable = null;
        for (var radius = 1; radius <= 4; radius++)
        {
            (int X, int Y)? best = null;
            var bestDistance = Fix.MaxValue;
            var bestOpen = false;
            for (var dy = -radius; dy <= radius; dy++)
            {
                for (var dx = -radius; dx <= radius; dx++)
                {
                    if (System.Math.Max(System.Math.Abs(dx), System.Math.Abs(dy)) != radius)
                        continue;
                    int x = cx + dx, y = cy + dy;
                    if (blocked.Contains((x, y)) || !Nav.IsPassable(x, y, unit.Stats.Movement))
                        continue;
                    var open = IsOpenCell(x, y, unit.Stats.Movement);
                    var distance = (FixVec2.CellCenter(x, y) - unit.Position).LengthSquared;
                    if ((open && !bestOpen) || (open == bestOpen && distance < bestDistance))
                    {
                        best = (x, y);
                        bestDistance = distance;
                        bestOpen = open;
                    }
                }
            }

            if (best != null && bestOpen)
                return best;
            passable ??= best;
        }

        return passable;
    }

    /// <summary>
    /// Units whose remaining path runs through <paramref name="cells"/> on <paramref name="layer"/> (just closed) plan a
    /// new one to the same end (layer of each waypoint: a repeated cell is a lift ride to the other layer).
    /// </summary>
    private void ReplanThrough(IReadOnlyCollection<(int X, int Y)> cells, int layer = SurfaceLayer)
    {
        if (cells.Count == 0)
            return;
        HashSet<(int X, int Y)>? set = null;
        foreach (var unit in _units)
        {
            if (!unit.IsAlive || unit.Path.Count == 0 || unit.Stats.Movement == MovementClass.Air)
                continue;
            set ??= cells as HashSet<(int X, int Y)> ?? cells.ToHashSet();
            var stepLayer = unit.LiftTicks > 0 && unit.Layer != unit.LiftTarget ? unit.LiftTarget : unit.Layer;
            for (var i = unit.PathIndex; i < unit.Path.Count; i++)
            {
                if (i > unit.PathIndex && unit.Path[i] == unit.Path[i - 1])
                    stepLayer = 1 - stepLayer;
                if (stepLayer != layer || !set.Contains(unit.Path[i]))
                    continue;
                ReplanToPathEnd(unit);
                break;
            }
        }
    }

    /// <summary>Works state for <see cref="StateHash"/> (pieces themselves are units and hashed there).</summary>
    private long WorksHash()
    {
        long hash = _worksJobs.Count * 31 + _builderJobs.Count + TerraformHash();
        foreach (var link in _laserLinks)
            hash = hash * 31 + link.TowerA * 7 + link.TowerB + (link.Active ? 1 : 0);
        foreach (var unit in _units)
        {
            if (_bridgeDecks.TryGetValue(unit.Id, out var deck))
                hash = hash * 31 + deck.X * 1009 + deck.Y;
        }

        return hash;
    }
}
