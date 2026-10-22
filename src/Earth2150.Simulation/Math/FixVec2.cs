namespace Earth2150.Simulation.Math;

/// <summary>Deterministic 2D vector on the ground plane (game X/Y, in cells).</summary>
public readonly record struct FixVec2(Fix X, Fix Y)
{
    public static readonly FixVec2 Zero = new(Fix.Zero, Fix.Zero);

    public static FixVec2 FromInt(int x, int y) => new(Fix.FromInt(x), Fix.FromInt(y));

    /// <summary>Centre of a grid cell.</summary>
    public static FixVec2 CellCenter(int x, int y) => new(Fix.FromInt(x) + Fix.Half, Fix.FromInt(y) + Fix.Half);

    public static FixVec2 operator +(FixVec2 a, FixVec2 b) => new(a.X + b.X, a.Y + b.Y);
    public static FixVec2 operator -(FixVec2 a, FixVec2 b) => new(a.X - b.X, a.Y - b.Y);
    public static FixVec2 operator *(FixVec2 a, Fix s) => new(a.X * s, a.Y * s);

    public Fix LengthSquared => X * X + Y * Y;
    public Fix Length => Fix.Sqrt(LengthSquared);

    public (int X, int Y) Cell => (X.FloorToInt(), Y.FloorToInt());

    /// <summary>Moves towards <paramref name="target"/> by at most <paramref name="step"/>; returns true when reached.</summary>
    public FixVec2 MoveTowards(FixVec2 target, Fix step, out bool reached)
    {
        var delta = target - this;
        var distance = delta.Length;
        if (distance <= step || distance == Fix.Zero)
        {
            reached = true;
            return target;
        }

        reached = false;
        return this + new FixVec2(delta.X * step / distance, delta.Y * step / distance);
    }
}
