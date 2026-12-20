using Earth2150.Simulation.Math;
using Earth2150.Simulation.Units;
using Earth2150.Simulation.Vision;

namespace Earth2150.Simulation;

/// <summary>
/// Minelayers lay mines (the original's commands MineTerrainClose / Medium / Far "Minenlegen 100% / 50% / 25%" over a
/// rectangle between (<paramref name="X1"/>, <paramref name="Y1"/>) and (<paramref name="X2"/>, <paramref name="Y2"/>),
/// MineTerrainLine "Minenlinie" along a line between them, and AddPoint "Mine legen" on the cell (X1, Y1), which joins the
/// points the minelayers already work through). See <see cref="MinePattern"/> and SimWorld.Mines.
/// </summary>
public sealed record LayMinesCommand(int Player, IReadOnlyList<int> UnitIds, MinePattern Pattern, int X1, int Y1, int X2, int Y2, int Layer = 0)
    : Command(Player);

/// <summary>A minelayer laid a mine.</summary>
public sealed record MineLaid(int Tick, int MineId, int SapperId, int Owner, int X, int Y, int Layer) : SimEvent(Tick);

/// <summary>A mine went off under <paramref name="VictimId"/>, or was destroyed by an area hit (VictimId 0).</summary>
public sealed record MineExploded(int Tick, int MineId, string Type, int Owner, int X, int Y, int Layer, int VictimId) : SimEvent(Tick);

/// <summary>A mine in a <see cref="WorldSnapshot"/>.</summary>
public sealed class MineSnapshot
{
    public int Id { get; set; }
    public string Type { get; set; } = "";
    public int Owner { get; set; }
    public int X { get; set; }
    public int Y { get; set; }
    public int Layer { get; set; }
    public int Damage { get; set; }
    public bool Piercing { get; set; } = true;
    public bool Energy { get; set; }
    public int Cost { get; set; }
    public string Mesh { get; set; } = "";
    public int Placed { get; set; }
    public int Countdown { get; set; }
    public int Seen { get; set; }
    public int SeenBefore { get; set; }
}

/// <summary>
/// Mines and minelayers, as Earth2150.exe has them (read 2026-10-22; docs/formats/PAR.md "Mines and minelayers"):
/// <list type="bullet">
/// <item><b>Laying.</b> A minelayer works through its points one by one: it drives to the cell, lowers the mine
/// (<see cref="SapperStats.DownTicks"/>), lays it and raises the arm (<see cref="SapperStats.UpTicks"/>), 5 seconds a mine
/// (Earth2150.exe 0x5323C3, 0x5324B3). A cell holds one mine per layer (0x53283A). Areas are walked row by row from the
/// corner nearest to the minelayer along the longer side, turning at the edges like a plough (0x532F50, 0x533200);
/// a point is taken when the minelayer could stand there and nothing else stands on it (0x533BF0). Lines are the cells a
/// half-cell walk from one cell centre to the other crosses, a step to the side inserted at every diagonal (0x411EA0).
/// Without mines on board it waits on the point and asks for supply (it does so on its own when the last one is laid).</item>
/// <item><b>Mines</b> look for an enemy on their cell every <see cref="MineCheckInterval"/> ticks (0x498170): a unit of a
/// player the mine's owner is at war with, standing on the cell (a building: covering it), on the ground and not
/// hovering (StandType 0 or 2, the LC units, pass, <see cref="UnitStats.TriggersMines"/>). The first one found takes
/// one hit of the mine's damage (it passes shields, armour counts) and the mine is gone; the kill counts for the mine's
/// owner in the statistics, no unit gains experience.</item>
/// <item><b>Seen</b> by the owner and its allies only. A minelayer uncovers enemy mines within
/// <see cref="SapperStats.LookRange"/> blocks of 4 × 4 cells for its side every <see cref="MineDetectInterval"/> ticks
/// (0x532CA0); an uncovered mine stays seen for 21 to 42 ticks after (the window shift of 0x4986C0). Radars do not
/// uncover mines (their mark is a no-op on mines). Area hits of an enemy destroy mines (one hit point) and count as a
/// kill for the shooter (0x49DA90 hits every entity).</item>
/// <item><b>Supply.</b> Mines on board count as the minelayer's ammunition (0x533DA0): supply transporters and supply
/// centres refill them at the mine's Cost each.</item>
/// </list>
/// Deterministic: minelayers and mines work in id order; the 25 % pattern draws from the world's random generator.
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>Ticks between two looks of a mine for an enemy on its cell (a countdown of 6, checked when it runs out).</summary>
    public const int MineCheckInterval = 7;

    /// <summary>Ticks between two looks of a minelayer for enemy mines (with the sight update, every 19 ticks, 0x469737).</summary>
    public const int MineDetectInterval = 19;

    /// <summary>Times a minelayer that did not reach its point tries again before it goes on to the next one.</summary>
    private const int MineDriveRetries = 3;

    private readonly List<Mine> _mines = [];

    /// <summary>Mines on the map, in the order they were laid.</summary>
    public IReadOnlyList<Mine> Mines => _mines;

    /// <summary>The mine on a cell of a layer, or null.</summary>
    public Mine? MineAt(int x, int y, int layer = SurfaceLayer)
    {
        foreach (var mine in _mines)
        {
            if (mine.X == x && mine.Y == y && mine.Layer == layer)
                return mine;
        }

        return null;
    }

    /// <summary>Whether <paramref name="player"/> sees a mine: its owner and the owner's allies, and anyone an enemy minelayer uncovered it for.</summary>
    public bool IsMineVisibleTo(int player, Mine mine) =>
        player == mine.Owner || SharesVision(mine.Owner, player) || (VisionGrid.IsPlayer(player) && ((mine.UncoveredFor >> player) & 1) != 0);

    /// <summary>Places a mine for <paramref name="owner"/> (minelayers, scripts and tests); null when the cell already holds one.</summary>
    public Mine? PlaceMine(MineStats stats, int owner, int x, int y, int layer = SurfaceLayer)
    {
        if (!Nav.InBounds(x, y) || MineAt(x, y, layer) != null)
            return null;
        var mine = new Mine
        {
            Id = _nextId++, Type = stats.Id, Owner = owner, X = x, Y = y, Layer = layer == UndergroundLayer ? UndergroundLayer : SurfaceLayer,
            Stats = stats, PlacedTick = Tick, CheckCountdown = MineCheckInterval - 1,
        };
        _mines.Add(mine);
        return mine;
    }

    // ---------------------------------------------------------------- orders

    private void ApplyMines(LayMinesCommand command)
    {
        var layer = command.Layer == UndergroundLayer ? UndergroundLayer : SurfaceLayer;
        foreach (var unit in OwnedUnits(command.Player, command.UnitIds))
        {
            if (unit.Stats.Sapper == null)
                continue;
            if (command.Pattern == MinePattern.Point)
            {
                AddMinePoint(unit, (command.X1, command.Y1), layer);
                continue;
            }

            // The original's MineTerrain* commands: ResetMinePoints, then the new points (nothing when none is good).
            var plan = command.Pattern == MinePattern.Line
                ? ListPlan(unit, MinePattern.Line, MineLine((command.X1, command.Y1), (command.X2, command.Y2)), layer)
                : AreaPlan(unit, command.Pattern, command.X1, command.Y1, command.X2, command.Y2, layer);
            if (plan == null)
            {
                if (unit.Order == UnitOrder.LayMines)
                    StopLayingMines(unit);
                continue;
            }

            StartLayingMines(unit, plan);
        }
    }

    /// <summary>
    /// "Mine legen" (the original's UserPoint0 / AddMinePoint): an area in progress is dropped; the cell joins the points
    /// to mine, and a minelayer that was doing something else starts with it.
    /// </summary>
    private void AddMinePoint(Unit unit, (int X, int Y) cell, int layer)
    {
        if (!Nav.InBounds(cell.X, cell.Y))
            return;
        if (unit.Order == UnitOrder.LayMines && unit.MinePlan is { IsArea: false } current && current.Layer == layer)
        {
            current.Points.Add(cell);
            return;
        }

        if (ListPlan(unit, MinePattern.Point, [cell], layer) is { } plan)
            StartLayingMines(unit, plan);
    }

    private void StartLayingMines(Unit unit, MinePlan plan)
    {
        unit.MinePlan = plan;
        unit.Order = UnitOrder.LayMines;
        unit.AttackOrderTargetId = 0;
        unit.AttackMoving = false;
        unit.AutoHarvest = false;
        unit.MineWork = MineWork.Driving;
        unit.MineTicks = 0;
        PlanPath(unit, (plan.X, plan.Y), plan.Layer);
    }

    private static void StopLayingMines(Unit unit)
    {
        unit.MinePlan = null;
        unit.MineWork = MineWork.None;
        unit.MineTicks = 0;
        if (unit.Order != UnitOrder.LayMines)
            return;
        unit.Order = UnitOrder.Idle;
        unit.Path.Clear();
    }

    /// <summary>
    /// The cells a minelayer would mine for an order, in its order (the HUD's preview and its click check; changes nothing). The 25 % field
    /// shows every cell it may pick, as the picks are drawn when it gets there. With <paramref name="known"/> the cells are
    /// judged by what that player knows of the map (see <see cref="IsGoodMinePoint"/>); the order itself is planned again by
    /// the map alone, the same on every peer.
    /// </summary>
    public IReadOnlyList<(int X, int Y)> PlanMines(Unit unit, MinePattern pattern, (int X, int Y) from, (int X, int Y) to, int layer = SurfaceLayer,
        int limit = 400, SiteKnowledge? known = null)
    {
        var cells = new List<(int X, int Y)>();
        var plan = pattern switch
        {
            MinePattern.Point => ListPlan(unit, MinePattern.Point, [from], layer, known),
            MinePattern.Line => ListPlan(unit, MinePattern.Line, MineLine(from, to), layer, known),
            _ => AreaPlan(unit, pattern == MinePattern.Far ? MinePattern.Close : pattern, from.X, from.Y, to.X, to.Y, layer, known),
        };
        while (plan != null && cells.Count < limit)
        {
            cells.Add((plan.X, plan.Y));
            if (!NextMinePoint(unit, plan, known))
                break;
        }

        return cells;
    }

    // ---------------------------------------------------------------- mining points

    /// <summary>
    /// A cell a minelayer may mine (Earth2150.exe 0x533BF0): on the map, ground it can stand on, and nothing else
    /// standing there (mines are no obstacle here; a cell with one is skipped when the minelayer gets there).
    /// <para>With <paramref name="known"/> (only the HUD's preview and its click check while the fog of war is on; a port decision, see
    /// docs/roadmap/interface.md "Building placement", under the fog of war): a cell the player never explored is not good,
    /// the ground and the buildings count as the player last saw them, and a unit only while the player sees it. The original's
    /// preview refuses unexplored land and judges the rest by the cells as they are, in sight or not (0x53BAD0, 0x53C430).</para>
    /// </summary>
    public bool IsGoodMinePoint(Unit unit, int x, int y, int layer, SiteKnowledge? known = null)
    {
        if (!Nav.InBounds(x, y) || Unexplored(x, y, layer, known) || !SiteNav(layer, known).IsPassable(x, y, unit.Stats.Movement))
            return false;
        foreach (var other in _units)
        {
            if (other.Id != unit.Id && other.IsAlive && other.Layer == layer && !other.IsAirborne && !other.IsStructure && other.Position.Cell == (x, y) &&
                (known == null || known.Sees(other)))
                return false;
        }

        return true;
    }

    /// <summary>
    /// The plan of an area (Earth2150.exe 0x532F50): it starts in the corner nearest to the minelayer and walks along the
    /// longer side (rows along x when the area is at least as wide as it is high); null when no cell of it is good.
    /// </summary>
    private MinePlan? AreaPlan(Unit unit, MinePattern pattern, int x1, int y1, int x2, int y2, int layer, SiteKnowledge? known = null)
    {
        int minX = System.Math.Clamp(System.Math.Min(x1, x2), 0, Nav.Width - 1), maxX = System.Math.Clamp(System.Math.Max(x1, x2), 0, Nav.Width - 1);
        int minY = System.Math.Clamp(System.Math.Min(y1, y2), 0, Nav.Height - 1), maxY = System.Math.Clamp(System.Math.Max(y1, y2), 0, Nav.Height - 1);
        var (sx, sy) = unit.Position.Cell;
        var nearMinX = System.Math.Abs(sx - minX) < System.Math.Abs(sx - maxX);
        var nearMinY = System.Math.Abs(sy - minY) <= System.Math.Abs(sy - maxY);
        var rows = maxX - minX >= maxY - minY;
        var plan = new MinePlan
        {
            Pattern = pattern, Layer = layer, MinX = minX, MinY = minY, MaxX = maxX, MaxY = maxY, X = nearMinX ? minX : maxX, Y = nearMinY ? minY : maxY,
            Mode = (nearMinX, nearMinY) switch
            {
                (true, true) => rows ? 0 : 4,
                (true, false) => rows ? 1 : 6,
                (false, true) => rows ? 2 : 5,
                _ => rows ? 3 : 7,
            },
        };
        return IsGoodMinePoint(unit, plan.X, plan.Y, layer, known) || NextAreaPoint(unit, plan, known) ? plan : null;
    }

    /// <summary>The plan of a line or of single points: the first good cell of the list; null when none is.</summary>
    private MinePlan? ListPlan(Unit unit, MinePattern pattern, IReadOnlyList<(int X, int Y)> cells, int layer, SiteKnowledge? known = null)
    {
        if (cells.Count == 0)
            return null;
        var plan = new MinePlan { Pattern = pattern, Layer = layer, X = cells[0].X, Y = cells[0].Y };
        plan.Points.AddRange(cells.Skip(1));
        return IsGoodMinePoint(unit, plan.X, plan.Y, layer, known) || NextListPoint(unit, plan, known) ? plan : null;
    }

    /// <summary>The next point of a plan (the original's NextMinePoint); false when it is done.</summary>
    private bool NextMinePoint(Unit unit, MinePlan plan, SiteKnowledge? known = null) =>
        plan.IsArea ? NextAreaPoint(unit, plan, known) : NextListPoint(unit, plan, known);

    private bool NextListPoint(Unit unit, MinePlan plan, SiteKnowledge? known)
    {
        while (plan.Points.Count > 0)
        {
            var (x, y) = plan.Points[0];
            plan.Points.RemoveAt(0);
            if (!IsGoodMinePoint(unit, x, y, plan.Layer, known))
                continue;
            plan.X = x;
            plan.Y = y;
            return true;
        }

        return false;
    }

    /// <summary>
    /// Walks an area to its next good point: every cell (100 %, 0x533200), every second with the rows offset (50 %,
    /// 0x533480), or every cell taken with a chance of one in three, at most three skipped in a row (25 %, 0x533880).
    /// </summary>
    private bool NextAreaPoint(Unit unit, MinePlan plan, SiteKnowledge? known)
    {
        var skipped = 0;
        while (StepArea(plan))
        {
            if (plan.X < plan.MinX || plan.X > plan.MaxX || plan.Y < plan.MinY || plan.Y > plan.MaxY || !IsGoodMinePoint(unit, plan.X, plan.Y, plan.Layer, known))
                continue;
            if (plan.Pattern != MinePattern.Far || Random.Next(3) == 0 || ++skipped >= 4)
                return true;
        }

        return false;
    }

    /// <summary>One step of the plough walk; false past the last row (see <see cref="NextAreaPoint"/>).</summary>
    private static bool StepArea(MinePlan p)
    {
        var step = p.Pattern == MinePattern.Medium ? 2 : 1;
        // Turning into the next row: 100 % and 25 % keep the column; 50 % moves one cell in, or onto the edge (0x5334D7).
        int Turn(int position, int edge, int inward) => step == 1 ? position : position == edge ? edge + inward : edge;
        switch (p.Mode)
        {
            case 0 or 1:
                if (p.X + step <= p.MaxX)
                {
                    p.X += step;
                    return true;
                }

                if (p.Mode == 0 ? p.Y >= p.MaxY : p.Y <= p.MinY)
                    return false;
                p.Y += p.Mode == 0 ? 1 : -1;
                p.X = Turn(p.X, p.MaxX, -1);
                p.Mode += 2;
                return true;
            case 2 or 3:
                if (p.X - step >= p.MinX)
                {
                    p.X -= step;
                    return true;
                }

                if (p.Mode == 2 ? p.Y >= p.MaxY : p.Y <= p.MinY)
                    return false;
                p.Y += p.Mode == 2 ? 1 : -1;
                p.X = Turn(p.X, p.MinX, 1);
                p.Mode -= 2;
                return true;
            case 4 or 5:
                if (p.Y + step <= p.MaxY)
                {
                    p.Y += step;
                    return true;
                }

                if (p.Mode == 4 ? p.X >= p.MaxX : p.X <= p.MinX)
                    return false;
                p.X += p.Mode == 4 ? 1 : -1;
                p.Y = Turn(p.Y, p.MaxY, -1);
                p.Mode += 2;
                return true;
            default:
                if (p.Y - step >= p.MinY)
                {
                    p.Y -= step;
                    return true;
                }

                if (p.Mode == 6 ? p.X >= p.MaxX : p.X <= p.MinX)
                    return false;
                p.X += p.Mode == 6 ? 1 : -1;
                p.Y = Turn(p.Y, p.MinY, 1);
                p.Mode -= 2;
                return true;
        }
    }

    /// <summary>
    /// The cells of a mine line (Earth2150.exe 0x411EA0): from cell centre to cell centre in steps of half a cell of the
    /// octagonal length (largest + smallest / 2), each new cell once; where a step changes both coordinates, the cell
    /// beside it along the steeper axis of travel comes first, so the line has no diagonal gaps.
    /// </summary>
    public static List<(int X, int Y)> MineLine((int X, int Y) from, (int X, int Y) to)
    {
        int x1 = from.X * 256 + 128, y1 = from.Y * 256 + 128, x2 = to.X * 256 + 128, y2 = to.Y * 256 + 128;
        int adx = System.Math.Abs(x2 - x1), ady = System.Math.Abs(y2 - y1);
        var length = adx < ady ? ady + adx / 2 : adx + ady / 2;
        int stepX = length > 0 ? ((x2 - x1) << 7) / length : 0, stepY = length > 0 ? ((y2 - y1) << 7) / length : 0;
        var steps = length / 128 + (length % 128 != 0 ? 1 : 0);
        var cells = new List<(int X, int Y)>();
        int px = from.X, py = from.Y, x = x1, y = y1;
        var first = true;
        while (true)
        {
            var last = false;
            if (steps == 0)
            {
                if (px == to.X && py == to.Y && !first)
                    break;
                last = true;
            }
            else
            {
                steps--;
            }

            int cx = x >> 8, cy = y >> 8;
            if (cx != px || cy != py || first)
            {
                if (cx != px && cy != py)
                {
                    if (System.Math.Abs(stepX) > System.Math.Abs(stepY))
                        px += stepX > 0 ? 1 : -1;
                    else
                        py += stepY > 0 ? 1 : -1;
                    cells.Add((px, py));
                }

                cells.Add((cx, cy));
                px = cx;
                py = cy;
                first = false;
            }

            x += stepX;
            y += stepY;
            if (last || cells.Count > 1024)
                break;
        }

        return cells;
    }

    // ---------------------------------------------------------------- per tick

    /// <summary>Minelayers at work, mines looking for enemies, minelayers uncovering enemy mines.</summary>
    private void UpdateMines()
    {
        foreach (var unit in _units)
        {
            if (unit.MinePlan != null || unit.MineWork != MineWork.None)
                UpdateMinelayer(unit);
        }

        if (_mines.Count == 0)
            return;
        TriggerMines();
        if (Tick % BannerInterval == 0)
        {
            foreach (var mine in _mines)
            {
                mine.SeenBefore = mine.SeenNow;
                mine.SeenNow = 0;
            }
        }

        if (Tick % MineDetectInterval == 0)
            DetectMines();
    }

    private void UpdateMinelayer(Unit unit)
    {
        if (!unit.IsAlive || unit.Stats.Sapper is not { } sapper || unit.MinePlan is not { } plan || unit.Order != UnitOrder.LayMines)
        {
            StopLayingMines(unit); // another order took over (the original resets its mining points on every other command)
            return;
        }

        if (unit.IsDisabled)
            return;
        switch (unit.MineWork)
        {
            case MineWork.Lowering:
                if (--unit.MineTicks > 0)
                    return;
                LayMine(unit, sapper);
                unit.MineWork = MineWork.Raising;
                unit.MineTicks = System.Math.Max(sapper.UpTicks, 1);
                return;
            case MineWork.Raising:
                if (--unit.MineTicks > 0)
                    return;
                NextPointOrDone(unit, plan);
                return;
            case MineWork.Waiting:
                if (unit.Mines <= 0)
                {
                    unit.SupplyRequested = true;
                    return;
                }

                BeginPut(unit, sapper);
                return;
        }

        // Driving (the script's MovingToMinePutPoint).
        if (unit.IsMoving)
            return;
        if (unit.Position.Cell == (plan.X, plan.Y) && unit.Layer == plan.Layer)
        {
            if (MineAt(plan.X, plan.Y, plan.Layer) != null)
                NextPointOrDone(unit, plan); // CallPutMine refuses a second mine
            else if (unit.Mines > 0)
                BeginPut(unit, sapper);
            else
            {
                unit.MineWork = MineWork.Waiting;
                unit.SupplyRequested = true;
            }

            return;
        }

        // Not there (pushed aside, or the way was blocked): drive again a few times, then go on to the next point.
        if (++unit.MineTicks <= MineDriveRetries)
        {
            PlanPath(unit, (plan.X, plan.Y), plan.Layer);
            if (unit.Path.Count > 0)
                return;
        }

        NextPointOrDone(unit, plan);
    }

    private static void BeginPut(Unit unit, SapperStats sapper)
    {
        unit.Path.Clear();
        unit.MineWork = MineWork.Lowering;
        unit.MineTicks = System.Math.Max(sapper.DownTicks, 1);
    }

    private void NextPointOrDone(Unit unit, MinePlan plan)
    {
        if (!NextMinePoint(unit, plan))
        {
            StopLayingMines(unit);
            return;
        }

        unit.MineWork = MineWork.Driving;
        unit.MineTicks = 0;
        PlanPath(unit, (plan.X, plan.Y), plan.Layer);
    }

    /// <summary>The mine leaves the minelayer at the bottom of the put animation (0x5324B3); the last one asks for supply.</summary>
    private void LayMine(Unit unit, SapperStats sapper)
    {
        var (x, y) = unit.Position.Cell;
        if (unit.Mines <= 0 || PlaceMine(sapper.Mine, unit.Owner, x, y, unit.Layer) is not { } mine)
            return;
        unit.Mines--;
        _events.Add(new MineLaid(Tick, mine.Id, unit.Id, unit.Owner, mine.X, mine.Y, mine.Layer));
        if (unit.Mines == 0)
            unit.SupplyRequested = true;
    }

    /// <summary>Every mine whose countdown ran out looks for an enemy on its cell; the first one (lowest id) sets it off.</summary>
    private void TriggerMines()
    {
        for (var i = 0; i < _mines.Count; i++)
        {
            var mine = _mines[i];
            if (mine.CheckCountdown-- > 0)
                continue;
            mine.CheckCountdown = MineCheckInterval - 1;
            if (VictimOf(mine) is not { } victim)
                continue;
            _mines.RemoveAt(i--);
            RememberRemoved(mine.Id, mine.Owner); // the statistics credit the mine's owner with the kill
            _events.Add(new MineExploded(Tick, mine.Id, mine.Type, mine.Owner, mine.X, mine.Y, mine.Layer, victim.Id));
            Damage(victim, mine.Stats.Weapon, mine.Stats.Damage, 1, mine.Id);
        }
    }

    private Unit? VictimOf(Mine mine)
    {
        foreach (var unit in _units)
        {
            if (!unit.IsAlive || unit.Layer != mine.Layer || unit.IsAirborne || !unit.Stats.TriggersMines || !AreHostile(mine.Owner, unit.Owner))
                continue;
            if (unit.IsStructure ? unit.Footprint.Contains((mine.X, mine.Y)) : unit.Position.Cell == (mine.X, mine.Y))
                return unit;
        }

        return null;
    }

    /// <summary>Minelayers uncover the enemy mines within their reach for their side (0x532CA0).</summary>
    private void DetectMines()
    {
        foreach (var unit in _units)
        {
            if (unit.Stats.Sapper is not { } sapper || !unit.IsAlive || !VisionGrid.IsPlayer(unit.Owner))
                continue;
            var viewers = ViewersOf(unit.Owner);
            var (x, y) = unit.Position.Cell;
            foreach (var mine in _mines)
            {
                if (mine.Layer == unit.Layer && !SharesVision(unit.Owner, mine.Owner) && InBlockDisc(x, y, mine.X, mine.Y, sapper.LookRange))
                    mine.SeenNow |= viewers;
            }
        }
    }

    /// <summary>The players that share <paramref name="owner"/>'s sight (itself and its allies), as a bit mask.</summary>
    private int ViewersOf(int owner)
    {
        var viewers = 0;
        for (var viewer = 0; viewer < VisionGrid.MaxPlayers; viewer++)
        {
            if (SharesVision(owner, viewer))
                viewers |= 1 << viewer;
        }

        return viewers;
    }

    /// <summary>An area hit (see <see cref="Impact"/>) destroys the shooter's enemies' mines within its radius; each is a kill.</summary>
    private void HitMinesInArea(int owner, int shooterId, FixVec2 at, int layer, Fix radius, int damage)
    {
        if (_mines.Count == 0 || radius <= Fix.Zero)
            return;
        var radiusSquared = radius * radius;
        for (var i = 0; i < _mines.Count; i++)
        {
            var mine = _mines[i];
            if (mine.Layer != layer || !AreHostile(owner, mine.Owner))
                continue;
            var offset = FixVec2.CellCenter(mine.X, mine.Y) - at;
            if (offset.LengthSquared > radiusSquared || (long)damage * (radius - offset.Length).Raw / radius.Raw <= 0)
                continue;
            _mines.RemoveAt(i--);
            RememberRemoved(mine.Id, mine.Owner);
            _events.Add(new MineExploded(Tick, mine.Id, mine.Type, mine.Owner, mine.X, mine.Y, mine.Layer, 0));
            CreditKill(shooterId, mine.Id, mine.Owner);
        }
    }

    // ---------------------------------------------------------------- supply (mines are the minelayer's ammunition)

    /// <summary>Mines a minelayer is short of (0 for everything else).</summary>
    public static int MissingMines(Unit unit) => unit.Stats.Sapper is { } sapper ? System.Math.Max(sapper.MaxMines - unit.Mines, 0) : 0;

    /// <summary>Hands mines over like rounds (at most <paramref name="available"/>, a 1/steps share with steps &gt; 0), paid at the mine's Cost.</summary>
    private static int ResupplyMines(Unit unit, int available, int steps, long money, ref int cost)
    {
        if (unit.Stats.Sapper is not { } sapper || available <= 0)
            return 0;
        var mines = System.Math.Min(MissingMines(unit), available);
        if (steps > 0)
            mines = System.Math.Min(mines, System.Math.Max(sapper.MaxMines / steps, 1));
        var price = System.Math.Max(sapper.Mine.Cost, 0);
        if (price > 0)
            mines = (int)System.Math.Min(mines, System.Math.Max(money - cost, 0) / price);
        if (mines <= 0)
            return 0;
        unit.Mines += mines;
        cost += mines * price;
        return mines;
    }

    // ---------------------------------------------------------------- snapshots and hash

    private void CaptureMines(WorldSnapshot snapshot)
    {
        foreach (var m in _mines)
        {
            snapshot.Mines.Add(new MineSnapshot
            {
                Id = m.Id, Type = m.Type, Owner = m.Owner, X = m.X, Y = m.Y, Layer = m.Layer, Damage = m.Stats.Damage, Piercing = m.Stats.ShieldPiercing,
                Energy = m.Stats.Energy, Cost = m.Stats.Cost, Mesh = m.Stats.Mesh, Placed = m.PlacedTick, Countdown = m.CheckCountdown, Seen = m.SeenNow,
                SeenBefore = m.SeenBefore,
            });
        }
    }

    private void RestoreMines(WorldSnapshot snapshot)
    {
        _mines.Clear();
        foreach (var m in snapshot.Mines)
        {
            _mines.Add(new Mine
            {
                Id = m.Id, Type = m.Type, Owner = m.Owner, X = m.X, Y = m.Y, Layer = m.Layer, PlacedTick = m.Placed,
                Stats = new MineStats(m.Type, m.Damage, m.Piercing, m.Energy, m.Cost, m.Mesh), CheckCountdown = m.Countdown, SeenNow = m.Seen,
                SeenBefore = m.SeenBefore,
            });
            _nextId = System.Math.Max(_nextId, m.Id + 1);
        }
    }

    /// <summary>Mines and minelayers at work for <see cref="StateHash"/> (0 without any, so older games hash as before).</summary>
    private ulong MineHash()
    {
        ulong hash = 0;
        void Mix(long v) => hash = (hash ^ (ulong)v) * 1099511628211UL + 0x9E3779B97F4A7C15UL;
        foreach (var m in _mines)
        {
            Mix(m.Id);
            Mix(m.X);
            Mix(m.Y);
            Mix(m.Layer);
            Mix(m.Owner);
            Mix(m.CheckCountdown);
            Mix(m.SeenNow);
            Mix(m.SeenBefore);
        }

        foreach (var unit in _units)
        {
            if (unit.Stats.Sapper is not { } sapper || (unit.MinePlan == null && unit.MineWork == MineWork.None && unit.Mines == sapper.MaxMines))
                continue;
            Mix(unit.Id);
            Mix(unit.Mines);
            Mix((int)unit.MineWork);
            Mix(unit.MineTicks);
            if (unit.MinePlan is not { } plan)
                continue;
            Mix(plan.X);
            Mix(plan.Y);
            Mix(plan.Mode);
            Mix(plan.Points.Count);
        }

        return hash;
    }
}
