namespace Earth2150.Simulation.Units;

/// <summary>
/// The mine a minelayer lays (the rules' <c>Mine</c> entity, EDMINE for every minelayer): <c>MineDamage</c> 1000 as one
/// hit of <c>MineTypeOfDamage</c> 2 (NoShield: it passes shields, armour counts), <c>Cost</c> 50 (the price of one mine
/// resupplied, as a round's), and its mesh (EDWMI) for the presentation.
/// </summary>
public sealed record MineStats(string Id, int Damage, bool ShieldPiercing = true, bool Energy = false, int Cost = 0, string Mesh = "")
{
    /// <summary>The hit a mine deals, as a weapon (the simulation's damage model takes weapons).</summary>
    public WeaponStats Weapon { get; } = new()
    {
        Id = Id, Range = Math.Fix.Zero, Damage = Damage, ShieldPiercing = ShieldPiercing, Energy = Energy,
    };
}

/// <summary>
/// Rules of a minelayer chassis (the rules' <c>Sapper</c>: EDUMI1/2, UCSUMI1/2): <see cref="MaxMines"/> (MaxMinesCount
/// 10 / 20) mines on board, <see cref="LookRange"/> (MinesLookRange 1) blocks of 4 × 4 cells within which it uncovers
/// enemy mines, and the put animation: <see cref="DownTicks"/> lowering the mine (AnimDownStart..AnimDownEnd), then
/// <see cref="UpTicks"/> raising the arm (AnimUpStart..AnimUpEnd), one frame per tick (Earth2150.exe 0x5323C3).
/// </summary>
public sealed record SapperStats(MineStats Mine, int MaxMines, int LookRange = 1, int DownTicks = 50, int UpTicks = 50);

/// <summary>
/// How a minelayer lays its mines (the original's commands and their point generators, Earth2150.exe 0x532F50):
/// <see cref="Close"/> every cell of the area ("Minenlegen 100%"), <see cref="Medium"/> every second cell, rows offset
/// (a chessboard, "50%"), <see cref="Far"/> each cell with a chance of one in three but never more than three skipped
/// in a row ("25%" on the button, about 41 % in fact), <see cref="Line"/> every cell of a line ("Minenlinie"),
/// <see cref="Point"/> one cell added to the points to mine ("Mine legen").
/// </summary>
public enum MinePattern
{
    Close,
    Medium,
    Far,
    Line,
    Point,
}

/// <summary>What a minelayer is doing with its mining points (presentation: the arm animation).</summary>
public enum MineWork
{
    None,
    /// <summary>On its way to the next point.</summary>
    Driving,
    /// <summary>Lowering a mine (the put animation's first half; the mine is laid at its end).</summary>
    Lowering,
    /// <summary>Raising the arm again.</summary>
    Raising,
    /// <summary>At a point without mines: waiting for supply (the original's WaitForMines).</summary>
    Waiting,
}

/// <summary>A mine lying on a cell (see SimWorld.Mines).</summary>
public sealed class Mine
{
    public required int Id { get; init; }
    /// <summary>The rules' entity (EDMINE).</summary>
    public required string Type { get; init; }
    /// <summary>The player slot of the minelayer that laid it.</summary>
    public required int Owner { get; init; }
    public required int X { get; init; }
    public required int Y { get; init; }
    /// <summary>0 surface, 1 underground.</summary>
    public int Layer { get; init; }
    public required MineStats Stats { get; init; }
    /// <summary>Tick it was laid.</summary>
    public int PlacedTick { get; init; }
    /// <summary>Ticks until it looks for an enemy on its cell again (the original's countdown at +0x74, from 6).</summary>
    internal int CheckCountdown { get; set; }
    /// <summary>Players an enemy minelayer uncovered it for in the current and the previous 21-tick window (bit per slot).</summary>
    internal int SeenNow { get; set; }
    internal int SeenBefore { get; set; }
    /// <summary>Players (bit per slot) an enemy minelayer has uncovered the mine for, now or in the last window.</summary>
    public int UncoveredFor => SeenNow | SeenBefore;
}

/// <summary>
/// A minelayer's points to mine (the original keeps them in the unit: the area at +0x1AC..+0x1BE, the line and point
/// list at +0x1C0): an area walked in rows like a plough from the corner nearest to the minelayer, or a list of cells.
/// </summary>
internal sealed class MinePlan
{
    public MinePattern Pattern { get; set; }
    public int Layer { get; set; }
    public int MinX { get; set; }
    public int MinY { get; set; }
    public int MaxX { get; set; }
    public int MaxY { get; set; }
    /// <summary>Areas: direction of the walk (0-3 along x, 4-7 along y; Earth2150.exe 0x533200).</summary>
    public int Mode { get; set; }
    /// <summary>The current point.</summary>
    public int X { get; set; }
    public int Y { get; set; }
    /// <summary>Lines and points: the cells after the current one.</summary>
    public List<(int X, int Y)> Points { get; } = [];
    public bool IsArea => Pattern is MinePattern.Close or MinePattern.Medium or MinePattern.Far;

    public override string ToString() =>
        $"{(int)Pattern},{Layer},{MinX},{MinY},{MaxX},{MaxY},{Mode},{X},{Y}" + (Points.Count == 0 ? "" : ";" + string.Join(';', Points.Select(p => $"{p.X},{p.Y}")));

    public static MinePlan? Parse(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return null;
        var parts = text.Split(';');
        var head = parts[0].Split(',').Select(s => int.TryParse(s, out var v) ? v : 0).ToArray();
        if (head.Length < 9)
            return null;
        var plan = new MinePlan
        {
            Pattern = (MinePattern)head[0], Layer = head[1], MinX = head[2], MinY = head[3], MaxX = head[4], MaxY = head[5], Mode = head[6], X = head[7],
            Y = head[8],
        };
        foreach (var part in parts.Skip(1))
        {
            var xy = part.Split(',');
            if (xy.Length == 2 && int.TryParse(xy[0], out var x) && int.TryParse(xy[1], out var y))
                plan.Points.Add((x, y));
        }

        return plan;
    }
}
