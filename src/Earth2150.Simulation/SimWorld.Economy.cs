using Earth2150.Simulation.Economy;
using Earth2150.Simulation.Math;
using Earth2150.Simulation.Units;

namespace Earth2150.Simulation;

/// <summary>
/// Economy: power balance, mines, refineries, mining refineries and harvester/transporter trips.
/// Ore â†’ credits conversion is a working assumption until confirmed from the original engine:
/// one container = <see cref="OrePerContainer"/> ore from the field = <see cref="CreditsPerContainer"/> credits. Game types
/// change the ore a container takes (ResourcesPerContainer, <see cref="OreTakenPerContainer"/>; SimWorld.GameRules).
/// </summary>
public sealed partial class SimWorld
{
    // Calibrated to the mission data: 12.5 credits per unit of LND ore (e.g. !342 needs 3200 ore -> 40000 CR).
    public const int OrePerContainer = 40;
    public const int CreditsPerContainer = 500;
    /// <summary>Radius (cells) around a mine's anchor from which it extracts ore.</summary>
    public const int MineRadius = 3;
    private const int UnloadTicksPerContainer = 20;
    private const int ResourceSearchRadius = 64;

    private readonly Dictionary<int, PlayerState> _players = new();
    // Ore cells found unreachable, per movement class: one flag per cell (searches test thousands of cells), plus a
    // set for anything off the grid.
    private readonly bool[]?[] _unreachableOreCells = new bool[]?[4];
    private readonly HashSet<(Navigation.MovementClass, int, int)> _unreachableOre = [];

    /// <summary>Nearest ore cell within <see cref="ResourceSearchRadius"/> not known to be unreachable for the movement class.</summary>
    private (int X, int Y)? NearestReachableOre(int x, int y, Navigation.MovementClass movement)
    {
        if (Profiler == null)
            return Resources.Nearest(x, y, ResourceSearchRadius, c => IsUnreachableOre(movement, c.X, c.Y));
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        var found = Resources.Nearest(x, y, ResourceSearchRadius, c => IsUnreachableOre(movement, c.X, c.Y));
        Profiler.OreSearchTicks += System.Diagnostics.Stopwatch.GetTimestamp() - started;
        Profiler.OreSearches++;
        return found;
    }

    private bool IsUnreachableOre(Navigation.MovementClass movement, int x, int y)
    {
        if ((uint)movement < 4 && (uint)x < (uint)Nav.Width && (uint)y < (uint)Nav.Height)
            return _unreachableOreCells[(int)movement] is { } cells && cells[y * Nav.Width + x];
        return _unreachableOre.Contains((movement, x, y));
    }

    private void MarkUnreachableOre(Navigation.MovementClass movement, int x, int y)
    {
        if ((uint)movement < 4 && (uint)x < (uint)Nav.Width && (uint)y < (uint)Nav.Height)
            (_unreachableOreCells[(int)movement] ??= new bool[Nav.Width * Nav.Height])[y * Nav.Width + x] = true;
        else
            _unreachableOre.Add((movement, x, y));
    }

    /// <summary>Remaining ore on the map.</summary>
    public ResourceField Resources { get; }

    public IReadOnlyCollection<PlayerState> Players => _players.Values;

    public PlayerState Player(int id)
    {
        if (!_players.TryGetValue(id, out var player))
            _players[id] = player = new PlayerState(id);
        return player;
    }

    public void SetMoney(int player, int money) => Player(player).Money = money;

    private void UpdateEconomy()
    {
        // Power networks: who has power, the batteries, the players' power totals (SimWorld.Power).
        UpdatePower();

        foreach (var unit in _units)
        {
            if (!unit.IsAlive)
                continue;
            if (unit.Stats.Structure is { } structure)
            {
                if (!unit.UnderConstruction)
                    UpdateStructureEconomy(unit, structure);
            }
            else if (unit.Stats.Harvest is { } harvest && unit.AutoHarvest && unit.Order is UnitOrder.Idle or UnitOrder.Harvest)
                UpdateHarvester(unit, harvest);
        }
    }

    private void UpdateStructureEconomy(Unit building, StructureStats s)
    {
        // A building works at full speed while its power network supplies it, and not at all without (SimWorld.Power).
        var ratio = building.HasPower ? Fix.One : Fix.Zero;
        var (ax, ay) = building.Position.Cell;
        switch (s.Role)
        {
            case StructureRole.Mine when building.Containers < s.Storage && s.TicksPerContainer > 0:
                if (building.WorkProgress < Fix.FromInt(s.TicksPerContainer))
                    building.WorkProgress += ratio;
                if (building.WorkProgress >= Fix.FromInt(s.TicksPerContainer) && Resources.Take(ax, ay, MineRadius, OreTakenPerContainer) > 0)
                {
                    building.Containers++;
                    building.WorkProgress -= Fix.FromInt(s.TicksPerContainer);
                }

                break;

            case StructureRole.Refinery when building.Containers > 0:
                building.WorkProgress += ratio;
                if (building.WorkProgress >= Fix.FromInt(System.Math.Max(s.SmeltTicks, 1)))
                {
                    building.WorkProgress = Fix.Zero;
                    building.Containers--;
                    Earn(building, CreditsPerContainer);
                }

                break;

            case StructureRole.MiningRefinery when s.TicksPerContainer > 0:
                building.WorkProgress += ratio;
                if (building.WorkProgress >= Fix.FromInt(s.TicksPerContainer))
                {
                    building.WorkProgress = Fix.Zero;
                    var ore = Resources.Take(ax, ay, MineRadius, OreTakenPerContainer);
                    if (ore > 0)
                        Earn(building, CreditsForOre(ore));
                }

                break;
        }
    }

    private void Earn(Unit building, int credits)
    {
        // A campaign mission's transport bases send their credits to the home base (SimWorld.Transport).
        if (TryShip(building, credits))
            return;
        Player(building.Owner).Money += credits;
        _events.Add(new CreditsEarned(Tick, building.Id, building.Owner, credits));
    }

    // ---------------------------------------------------------------- harvesters

    private void UpdateHarvester(Unit unit, HarvestStats h)
    {
        switch (unit.Harvest)
        {
            case HarvestState.Idle:
                // A trip that ended short of its ore, mine or refinery (it stopped short of units waiting there, SimWorld.Cells) sets
                // out again a second later at the soonest: in a queue out of reach it planned its way again every other tick. The wait is
                // the harvester's own, so it keeps its harvest order meanwhile: a countdown left by whatever took that order away (a
                // chase, a build, a new owner, a new harvest order) does not hold the next trip back. It also ends as soon as what the
                // trip went for is gone (the mine or refinery destroyed, the ore dug out).
                if (unit.RepathCountdown > 0)
                {
                    if (unit.Order == UnitOrder.Harvest && TripTargetRemains(unit, h))
                    {
                        unit.RepathCountdown--;
                        break;
                    }

                    unit.RepathCountdown = 0;
                }

                if (unit.Containers >= h.Capacity || (unit.Containers > 0 && !SourceAvailable(unit, h)))
                    GoToRefinery(unit);
                else
                    GoToSource(unit, h);
                break;

            case HarvestState.ToSource when unit.Path.Count == 0 || ArrivedEarly(unit, h):
                if (h.Mode == HarvestMode.Dig)
                {
                    // Only dig when actually next to the ore cell. Short of it the harvester looks again; the ore is not marked
                    // unreachable here: GoToSource found a way to it, and a way ends short when the harvester gave it up waiting
                    // for cells other units hold (SimWorld.Cells.WaitForCell), not because the ore cannot be reached.
                    var (hx, hy) = unit.Position.Cell;
                    var adjacent = System.Math.Max(System.Math.Abs(hx - unit.HarvestCell.X), System.Math.Abs(hy - unit.HarvestCell.Y)) <= 1;
                    unit.Harvest = adjacent && Resources[unit.HarvestCell.X, unit.HarvestCell.Y] > 0 ? HarvestState.Loading : HarvestState.Idle;
                    if (!adjacent && Resources[unit.HarvestCell.X, unit.HarvestCell.Y] > 0)
                        unit.RepathCountdown = RepathInterval;
                }
                else
                {
                    var mine = Find(unit.HarvestTargetId);
                    var near = mine is { IsAlive: true } && IsNear(unit, mine);
                    unit.Harvest = near ? HarvestState.Loading : HarvestState.Idle;
                    if (!near && mine is { IsAlive: true })
                        unit.RepathCountdown = RepathInterval;
                }

                unit.WorkProgress = Fix.Zero;
                break;

            case HarvestState.Loading:
                Load(unit, h);
                break;

            case HarvestState.ToRefinery when unit.Path.Count == 0 || (Find(unit.HarvestTargetId) is { } r && IsNear(unit, r)):
            {
                var refinery = Find(unit.HarvestTargetId);
                var near = refinery is { IsAlive: true } && IsNear(unit, refinery);
                unit.Harvest = near ? HarvestState.Unloading : HarvestState.Idle;
                if (!near && refinery is { IsAlive: true })
                    unit.RepathCountdown = RepathInterval;
                unit.WorkProgress = Fix.Zero;
                break;
            }

            case HarvestState.Unloading:
            {
                var refinery = Find(unit.HarvestTargetId);
                if (refinery is not { IsAlive: true } || unit.Containers == 0)
                {
                    unit.Harvest = HarvestState.Idle;
                    break;
                }

                unit.WorkProgress += Fix.One;
                if (unit.WorkProgress >= Fix.FromInt(UnloadTicksPerContainer))
                {
                    unit.WorkProgress = Fix.Zero;
                    unit.Containers--;
                    refinery.Containers++;
                }

                break;
            }
        }
    }

    private void Load(Unit unit, HarvestStats h)
    {
        if (h.Mode == HarvestMode.Dig)
        {
            unit.WorkProgress += Fix.One;
            if (unit.WorkProgress < Fix.FromInt(h.TicksPerContainer))
                return;
            unit.WorkProgress = Fix.Zero;
            var (cx, cy) = unit.HarvestCell;
            if (Resources.Take(cx, cy, 1, OreTakenPerContainer) > 0)
                unit.Containers++;
            if (unit.Containers >= h.Capacity || !Resources.HasAny(cx, cy, 1))
                unit.Harvest = HarvestState.Idle;
            return;
        }

        var mine = Find(unit.HarvestTargetId);
        if (mine is not { IsAlive: true })
        {
            unit.Harvest = HarvestState.Idle;
            return;
        }

        if (mine.Containers == 0)
        {
            // Mine is empty: deliver what we have, otherwise wait here for the next container (unless its ore is gone:
            // then look for a mine that still produces).
            if (unit.Containers > 0 || !MineCanProduce(mine))
                unit.Harvest = HarvestState.Idle;
            return;
        }

        unit.WorkProgress += Fix.One;
        if (unit.WorkProgress < Fix.FromInt(h.TicksPerContainer))
            return;
        unit.WorkProgress = Fix.Zero;
        mine.Containers--;
        unit.Containers++;
        if (unit.Containers >= h.Capacity)
            unit.Harvest = HarvestState.Idle;
    }

    /// <summary>Whether a mine still has ore within its radius (a mined-out mine never fills again).</summary>
    private bool MineCanProduce(Unit mine) => Resources.HasAny(mine.Position.Cell.X, mine.Position.Cell.Y, MineRadius);

    /// <summary>
    /// Whether what a harvester's last trip went for is still there: the mine or refinery it set out for, or for a digging trip
    /// (which names no unit, see GoToSource) ore on its cell.
    /// </summary>
    private bool TripTargetRemains(Unit unit, HarvestStats h) =>
        h.Mode == HarvestMode.Dig && unit.HarvestTargetId == 0
            ? Resources[unit.HarvestCell.X, unit.HarvestCell.Y] > 0
            : Find(unit.HarvestTargetId) is { IsAlive: true };

    private bool SourceAvailable(Unit unit, HarvestStats h)
    {
        if (h.Mode == HarvestMode.Dig)
            return NearestReachableOre(unit.Position.Cell.X, unit.Position.Cell.Y, unit.Stats.Movement) != null;
        return _units.Any(u => u.IsAlive && u.Owner == unit.Owner && u.Stats.Structure?.Role == StructureRole.Mine && u.Containers > 0);
    }

    private void GoToSource(Unit unit, HarvestStats h)
    {
        if (h.Mode == HarvestMode.Dig)
        {
            // Nearest ore this unit can actually reach (cells found unreachable are remembered per movement class).
            var (ux, uy) = unit.Position.Cell;
            var movement = unit.Stats.Movement;
            var found = false;
            for (var attempt = 0; attempt < 6 && !found; attempt++)
            {
                if (NearestReachableOre(ux, uy, movement) is not { } cell)
                    break;
                PlanPath(unit, cell);
                var end = unit.Path.Count > 0 ? unit.Path[^1] : (ux, uy);
                if (System.Math.Max(System.Math.Abs(end.Item1 - cell.X), System.Math.Abs(end.Item2 - cell.Y)) <= 1)
                {
                    unit.HarvestCell = cell;
                    found = true;
                }
                else
                {
                    MarkUnreachableOre(movement, cell.X, cell.Y);
                }
            }

            if (!found)
            {
                unit.Path.Clear();
                unit.Order = UnitOrder.Idle;
                return;
            }

            unit.HarvestTargetId = 0; // a digging trip goes for a cell, not for the refinery of the last one (TripTargetRemains)
        }
        else
        {
            // Prefer the nearest mine that has containers waiting, else the nearest mine that still has ore around it,
            // else the nearest mine.
            var mines = _units.Where(u => u.IsAlive && u.Owner == unit.Owner && u.Stats.Structure?.Role == StructureRole.Mine).ToList();
            var mine = Nearest(unit, mines.Where(m => m.Containers > 0)) ?? Nearest(unit, mines.Where(MineCanProduce)) ?? Nearest(unit, mines);
            if (mine == null)
            {
                unit.Order = UnitOrder.Idle;
                return;
            }

            unit.HarvestTargetId = mine.Id;
            PlanPath(unit, ApproachCell(unit.Position, mine));
        }

        unit.Harvest = HarvestState.ToSource;
        unit.Order = UnitOrder.Harvest;
    }

    private void GoToRefinery(Unit unit)
    {
        var refinery = Nearest(unit, _units.Where(u => u.IsAlive && u.Owner == unit.Owner && u.Stats.Structure?.Role == StructureRole.Refinery));
        if (refinery == null)
        {
            unit.Order = UnitOrder.Idle;
            return;
        }

        unit.HarvestTargetId = refinery.Id;
        PlanPath(unit, ApproachCell(unit.Position, refinery));
        unit.Harvest = HarvestState.ToRefinery;
        unit.Order = UnitOrder.Harvest;
    }

    private static Unit? Nearest(Unit from, IEnumerable<Unit> candidates)
    {
        Unit? best = null;
        var bestDistance = Fix.MaxValue;
        foreach (var c in candidates)
        {
            var d = (c.Position - from.Position).LengthSquared;
            if (d < bestDistance)
            {
                best = c;
                bestDistance = d;
            }
        }

        return best;
    }

    /// <summary>
    /// The passable cell next to a building's footprint that is closest to <paramref name="from"/>, preferring cells the
    /// unit there can reach (same walkable area, not a pocket on the far side of a cliff or behind another building).
    /// </summary>
    private (int X, int Y) ApproachCell(FixVec2 from, Unit building, Navigation.MovementClass movement = Navigation.MovementClass.Ground)
    {
        var nav = NavFor(building.Layer);
        var footprint = building.Footprint.Count > 0 ? building.Footprint : [building.Position.Cell];
        var occupied = footprint.ToHashSet();
        var area = ReachableArea(from.Cell, movement, building.Layer);
        (int X, int Y) best = building.Position.Cell;
        var bestDistance = Fix.MaxValue;
        var bestReachable = false;
        foreach (var (fx, fy) in footprint)
        {
            for (var dy = -1; dy <= 1; dy++)
            {
                for (var dx = -1; dx <= 1; dx++)
                {
                    var cell = (fx + dx, fy + dy);
                    if (occupied.Contains(cell) || !nav.IsPassable(cell.Item1, cell.Item2, movement))
                        continue;
                    var reachable = area != 0 && PathfinderFor(building.Layer).Region(cell.Item1, cell.Item2, movement, out _) == area;
                    var d = (FixVec2.CellCenter(cell.Item1, cell.Item2) - from).LengthSquared;
                    if ((reachable && !bestReachable) || (reachable == bestReachable && d < bestDistance))
                    {
                        best = cell;
                        bestDistance = d;
                        bestReachable = reachable;
                    }
                }
            }
        }

        return best;
    }

    /// <summary>
    /// Walkable area (pathfinder region) a unit at <paramref name="cell"/> moves in: its own cell's, or when it stands on a
    /// blocked cell that of its first passable orthogonal neighbour (E, W, S, N). 0 for aircraft (they go anywhere) or none.
    /// </summary>
    private int ReachableArea((int X, int Y) cell, Navigation.MovementClass movement, int layer)
    {
        if (movement == Navigation.MovementClass.Air)
            return 0;
        var pathfinder = PathfinderFor(layer);
        var area = pathfinder.Region(cell.X, cell.Y, movement, out _);
        if (area != 0)
            return area;
        foreach (var (x, y) in new[] { (cell.X + 1, cell.Y), (cell.X - 1, cell.Y), (cell.X, cell.Y + 1), (cell.X, cell.Y - 1) })
        {
            area = pathfinder.Region(x, y, movement, out _);
            if (area != 0)
                return area;
        }

        return 0;
    }

    /// <summary>Reached the source before the end of the path (e.g. nudged by other units): stop and start loading.</summary>
    private bool ArrivedEarly(Unit unit, HarvestStats h)
    {
        var arrived = h.Mode == HarvestMode.Dig
            ? (FixVec2.CellCenter(unit.HarvestCell.X, unit.HarvestCell.Y) - unit.Position).LengthSquared <= Fix.Half * Fix.Half
            : Find(unit.HarvestTargetId) is { } mine && IsNear(unit, mine);
        if (arrived)
            unit.Path.Clear();
        return arrived;
    }

    /// <summary>
    /// Within two cells of any footprint cell centre: covers a diagonal approach cell (1.41) plus the movement
    /// arrival tolerance, so units that stop slightly short still count as arrived.
    /// </summary>
    private static bool IsNear(Unit unit, Unit building)
    {
        var limit = Fix.FromInt(2);
        var footprint = building.Footprint.Count > 0 ? building.Footprint : [building.Position.Cell];
        return footprint.Any(c => (FixVec2.CellCenter(c.X, c.Y) - unit.Position).LengthSquared <= limit * limit);
    }
}
