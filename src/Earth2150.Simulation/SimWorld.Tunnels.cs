using Earth2150.Simulation.Math;
using Earth2150.Simulation.Navigation;
using Earth2150.Simulation.Units;

namespace Earth2150.Simulation;

/// <summary>A builder dug a tunnel cell with a profile id (presentation adds it to the underground).</summary>
public sealed record TunnelDug(int Tick, int X, int Y, int TunnelId) : SimEvent(Tick);

/// <summary>A finished surface entrance was connected: the room below was dug and the lift's lower end placed.</summary>
public sealed record EntranceOpened(int Tick, int SurfaceId, int UndergroundId, int X, int Y) : SimEvent(Tick);

/// <summary>
/// Builder works underground. <see cref="DigTunnelCommand"/> makes builders dig a straight tunnel cell by cell
/// (Builder.TunnelBuildTime ticks each, shared by all builders of the order), each new cell taking the builders'
/// tunnel profile (Builder.TunnelNumber) and becoming passable underground; hard rock (LND 0x41) cannot be dug. A tunnel
/// entrance built on the surface is connected when finished: a 3×3 room with the entrance's profile
/// (Building.BuildingTunnelNumber) is dug below it and the lift's lower end (EDBEN2, UCSBEN2) placed there.
/// The tunnel plane changes only through these steps, so it is part of <see cref="StateHash"/>.
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>Longest tunnel one order digs (cells along the line).</summary>
    public const int MaxTunnelLength = 32;

    private const byte SolidRock = 0x40;
    private const byte HardRock = 0x41;

    private byte[]? _tunnelPlane;
    private readonly SortedDictionary<int, DigOrder> _digOrders = new();
    private readonly HashSet<int> _linkedEntrances = [];
    /// <summary>Cells builders and entrances dug (y * width + x → tunnel profile id): carried in world snapshots.</summary>
    private readonly SortedDictionary<int, byte> _dugCells = new();
    private long _tunnelHash;

    /// <summary>Tunnel cells dug since the level was loaded (by builders and new entrances), in cell order.</summary>
    public IEnumerable<(int X, int Y, int TunnelId)> DugCells => _dugCells.Select(kv => (kv.Key % Nav.Width, kv.Key / Nav.Width, (int)kv.Value));

    /// <summary>Cells one dig order still has to dig, shared by its builders.</summary>
    private sealed class DigOrder
    {
        public required List<(int X, int Y)> Cells { get; init; }
        public required int TunnelId { get; init; }
        public required int TicksPerCell { get; init; }
        public int Index { get; set; }
        public int Progress { get; set; }
        public bool Cancelled { get; set; }
    }

    /// <summary>
    /// Tunnel plane of the underground (as the LND stores it per cell: profile id 0..63, 0x40 rock, 0x41 hard rock). Set
    /// with <see cref="SetUnderground"/>; without one, every blocked underground cell counts as rock.
    /// </summary>
    public byte TunnelValueAt(int x, int y)
    {
        if (!Nav.InBounds(x, y))
            return SolidRock;
        if (_tunnelPlane != null)
            return _tunnelPlane[y * Nav.Width + x];
        return Underground.TerrainCost(x, y) == NavGrid.Blocked ? SolidRock : (byte)0;
    }

    /// <summary>Whether a builder may dig the cell: rock (not hard rock), inside the map and away from its edge.</summary>
    public bool CanDig(int x, int y) =>
        x >= 1 && y >= 1 && x < Nav.Width - 1 && y < Nav.Height - 1 && TunnelValueAt(x, y) == SolidRock;

    /// <summary>
    /// Cells a <see cref="DigTunnelCommand"/> digs, in order: the 8-direction line from <paramref name="from"/>, with a
    /// side step before every diagonal step (units cannot squeeze between diagonal cells) and, when
    /// <paramref name="wide"/>, a second lane on the +x/+y side.
    /// </summary>
    public static List<(int X, int Y)> TunnelLine((int X, int Y) from, (int X, int Y) to, bool wide)
    {
        var line = WorksLine(from, to, axisOnly: false, MaxTunnelLength);
        var horizontal = line.Count > 1 && line[^1].Y == line[0].Y;
        var cells = new List<(int X, int Y)>();
        void Add((int X, int Y) cell)
        {
            if (!cells.Contains(cell))
                cells.Add(cell);
        }

        for (var i = 0; i < line.Count; i++)
        {
            var cell = line[i];
            if (i > 0 && line[i - 1] is var previous && previous.X != cell.X && previous.Y != cell.Y)
                Add((cell.X, previous.Y)); // stair step
            Add(cell);
            if (wide)
                Add(horizontal ? (cell.X, cell.Y + 1) : (cell.X + 1, cell.Y));
        }

        return cells;
    }

    private void ApplyDig(DigTunnelCommand dig)
    {
        var builders = OwnedUnits(dig.Player, dig.BuilderIds).Where(u => u.Stats.Builder is { TunnelId: >= 0 }).ToList();
        if (builders.Count == 0 || !HasUnderground)
        {
            Reject(dig.Player, "no tunnel builder");
            return;
        }

        var cells = TunnelLine(dig.From, dig.To, dig.Wide).Where(c => !IsTunnelCell(c.X, c.Y)).ToList();
        if (cells.Count == 0)
            return; // already open
        if (!Orthogonal.Any(d => IsTunnelCell(cells[0].X + d.Dx, cells[0].Y + d.Dy)))
        {
            Reject(dig.Player, "tunnel not connected");
            return;
        }

        if (cells.Any(c => !CanDig(c.X, c.Y)))
        {
            Reject(dig.Player, "hard rock");
            return;
        }

        var stats = builders[0].Stats.Builder!;
        var order = new DigOrder { Cells = cells, TunnelId = stats.TunnelId, TicksPerCell = System.Math.Max(stats.TunnelTicks, 1) };
        foreach (var builder in builders)
        {
            _digOrders[builder.Id] = order;
            builder.Order = UnitOrder.Dig;
            builder.AttackOrderTargetId = 0;
            builder.AttackMoving = false;
            builder.AutoHarvest = false;
            builder.Path.Clear();
        }
    }

    private static readonly (int Dx, int Dy)[] Orthogonal = [(0, -1), (-1, 0), (1, 0), (0, 1)];

    /// <summary>Whether the cell is open tunnel (whether or not something stands in it).</summary>
    private bool IsTunnelCell(int x, int y) => (TunnelValueAt(x, y) & SolidRock) == 0;

    /// <summary>Digging and entrance connections, once per tick after construction.</summary>
    private void UpdateUnderground()
    {
        ConnectEntrances();
        if (_digOrders.Count == 0)
            return;

        List<int>? done = null;
        foreach (var (id, order) in _digOrders)
        {
            if (Find(id) is not { IsAlive: true } builder || builder.Order != UnitOrder.Dig || order.Cancelled)
            {
                (done ??= []).Add(id);
                continue;
            }

            while (order.Index < order.Cells.Count && IsTunnelCell(order.Cells[order.Index].X, order.Cells[order.Index].Y))
            {
                order.Index++;
                order.Progress = 0;
            }

            if (order.Index >= order.Cells.Count)
            {
                builder.Order = UnitOrder.Idle;
                (done ??= []).Add(id);
                continue;
            }

            var target = order.Cells[order.Index];
            if (!CanDig(target.X, target.Y))
            {
                Reject(builder.Owner, "hard rock");
                order.Cancelled = true;
                builder.Order = UnitOrder.Idle;
                (done ??= []).Add(id);
                continue;
            }

            var (bx, by) = builder.Position.Cell;
            var beside = builder.Layer == UndergroundLayer && System.Math.Abs(bx - target.X) + System.Math.Abs(by - target.Y) == 1;
            if (builder.BuildArm != BuildArmPhase.Down)
                continue; // its crane goes down first (SimWorld.BuildArm)
            if (builder.StepActive && !builder.IsMoving)
                continue; // it finishes its last segment (a stop at the centre) and digs, or looks for its spot, once at rest
            if (beside && !builder.IsMoving && builder.LiftTicks == 0)
            {
                // Every builder working next to the cell adds its share.
                builder.Heading = BinaryAngle.Atan2(Fix.FromInt(target.Y - by), Fix.FromInt(target.X - bx));
                MarkWorked(builder, UnitOrder.Dig);
                if (++order.Progress >= order.TicksPerCell)
                {
                    DigCell(target.X, target.Y, order.TunnelId);
                    order.Index++;
                    order.Progress = 0;
                }
            }
            else if (!builder.IsMoving && builder.LiftTicks == 0)
            {
                if (StandCellFor(target, builder) is { } stand)
                {
                    // A path that ends anywhere but at the spot underground (no entrance on the way) is no use.
                    PlanPath(builder, stand, UndergroundLayer);
                    var arrives = builder.Path.Count == 0
                        ? builder.Layer == UndergroundLayer && builder.Position.Cell == stand
                        : builder.Path[^1] == stand && PathEndLayer(builder) == UndergroundLayer;
                    if (!arrives)
                    {
                        builder.Path.Clear();
                        order.Cancelled = true;
                    }
                }
                else
                {
                    order.Cancelled = true; // the line lost its connection
                }

                if (order.Cancelled)
                {
                    Reject(builder.Owner, "tunnel not reachable");
                    builder.Order = UnitOrder.Idle;
                    (done ??= []).Add(id);
                }
            }
        }

        if (done != null)
        {
            foreach (var id in done)
                _digOrders.Remove(id);
        }
    }

    /// <summary>The open tunnel cell beside <paramref name="target"/> (orthogonally) closest to the builder.</summary>
    private (int X, int Y)? StandCellFor((int X, int Y) target, Unit builder)
    {
        (int X, int Y)? best = null;
        var bestDistance = long.MaxValue;
        foreach (var (dx, dy) in Orthogonal)
        {
            int x = target.X + dx, y = target.Y + dy;
            if (!Underground.IsPassable(x, y, builder.Stats.Movement))
                continue;
            var offset = FixVec2.CellCenter(x, y) - builder.Position;
            var distance = offset.LengthSquared.Raw;
            if (distance < bestDistance)
            {
                best = (x, y);
                bestDistance = distance;
            }
        }

        return best;
    }

    /// <summary>Opens a rock cell as tunnel with a profile of <paramref name="tunnelId"/>'s family (the variant varies per cell).</summary>
    private void DigCell(int x, int y, int tunnelId)
    {
        var id = (tunnelId & ~3) | ((x * 7 + y * 13) & 3);
        OpenTunnelCell(x, y, (byte)id);
        _tunnelHash = _tunnelHash * 31 + ((long)y * Nav.Width + x) * 64 + id;
        _events.Add(new TunnelDug(Tick, x, y, id));
    }

    /// <summary>A cell becomes open tunnel with a profile id (digging, or a carried world being restored).</summary>
    private void OpenTunnelCell(int x, int y, byte id)
    {
        if (_tunnelPlane != null)
            _tunnelPlane[y * Nav.Width + x] = id;
        Underground.SetTerrainCost(x, y, NavGrid.Normal);
        _dugCells[y * Nav.Width + x] = id;
    }

    /// <summary>
    /// Connects finished surface entrances: their lift cell is freed (they are placed with their model's footprint) and,
    /// unless the level already has the lower end there, a room is dug below and the lower end placed.
    /// </summary>
    private void ConnectEntrances()
    {
        List<Unit>? fresh = null;
        foreach (var unit in _units)
        {
            if (unit.Layer == SurfaceLayer && unit.IsAlive && !unit.UnderConstruction && unit.Stats.Structure?.Role == StructureRole.TunnelEntrance &&
                !_linkedEntrances.Contains(unit.Id))
                (fresh ??= []).Add(unit);
        }

        if (fresh == null)
            return;
        foreach (var entrance in fresh)
        {
            _linkedEntrances.Add(entrance.Id);
            ReleaseFootprint(entrance);
            entrance.Footprint = [];

            var (x, y) = entrance.Position.Cell;
            if (!HasUnderground || _units.Any(u => u.IsAlive && u.Layer == UndergroundLayer && u.Position.Cell == (x, y) &&
                                                   u.Stats.Structure?.Role == StructureRole.TunnelEntrance))
                continue;
            if (!CanDig(x, y) && !IsTunnelCell(x, y))
            {
                Reject(entrance.Owner, "hard rock");
                continue;
            }

            var stats = entrance.Stats.Structure!;
            for (var dy = -1; dy <= 1; dy++)
            {
                for (var dx = -1; dx <= 1; dx++)
                {
                    if (CanDig(x + dx, y + dy))
                        DigCell(x + dx, y + dy, stats.TunnelId >= 0 ? stats.TunnelId : 32);
                }
            }

            var blueprint = stats.LowerEntrance ?? entrance.TypeId;
            var lower = SpawnStructure(blueprint, entrance.Owner, (x, y), entrance.Heading, Resolve(blueprint), [], UndergroundLayer);
            _linkedEntrances.Add(lower.Id);
            _events.Add(new EntranceOpened(Tick, entrance.Id, lower.Id, x, y));
        }
    }

    private long UndergroundHash()
    {
        var hash = _tunnelHash * 31 + _linkedEntrances.Count;
        foreach (var (id, order) in _digOrders)
            hash = hash * 31 + id * 1009 + order.Index * 97 + order.Progress;
        return hash;
    }
}
