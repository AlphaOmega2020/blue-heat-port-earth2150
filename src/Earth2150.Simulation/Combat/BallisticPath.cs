using Earth2150.Simulation.Math;

namespace Earth2150.Simulation.Combat;

/// <summary>
/// The flight of artillery shells and super missiles (missile types 7 and 14; Earth2150.exe 0x4A2B90 sets it up, 0x4A08A0
/// flies it): a climb along the launch pitch to 16 cells above the launch point (at most 31 cells above sea level),
/// a hidden wait at that height, and a straight dive onto the aim point at about 62°. Type 7 speeds up over its first
/// 30 ticks (n × Speed / 30); type 14 starts at full speed. During the wait the missile covers <c>Speed</c> on the ground
/// per tick; in the climb and the dive <c>Speed</c> is its speed in space. The aim is fixed at launch, so the whole
/// flight is a function of the ticks flown: projectiles (unit artillery) and super missiles share it.
/// </summary>
public readonly struct BallisticPath
{
    /// <summary>The climb's top: 4096 height units (16 cells) above the launch, at most 7936 (31 cells).</summary>
    public static readonly Fix ClimbHeight = Fix.FromInt(16), Ceiling = Fix.FromRatio(7936, 256);

    /// <summary>Ticks over which type 7 reaches full speed.</summary>
    public const int RampTicks = 30;

    /// <summary>
    /// The dive's slope: the re-entry point lies (top − aim height) / tan(61.875°) before the aim (the tangent table's
    /// entry 44, flt_A695B0 ≈ 1.871; the cotangent as a ratio 0.5345 ≈ 35029 / 65536).
    /// </summary>
    private static readonly Fix DiveRun = Fix.FromRaw(35029);

    /// <summary>The launch pitch at least (binary angle: 44 steps of 256), and straight up.</summary>
    public const int MinPitch = 44 << 8, Vertical = 64 << 8;

    public FixVec2 From { get; }
    public Fix FromHeight { get; }
    public FixVec2 To { get; }
    public Fix ToHeight { get; }
    /// <summary>Cells per tick (the missile's Speed / 256).</summary>
    public Fix Speed { get; }
    /// <summary>Type 7: the first <see cref="RampTicks"/> ticks speed up.</summary>
    public bool Ramp { get; }
    /// <summary>Launch pitch (binary angle; <see cref="Vertical"/> for silos and plasma cannons).</summary>
    public int Pitch { get; }

    /// <summary>Ticks of the climb, of the hidden wait and of the dive.</summary>
    public int ClimbTicks { get; }
    public int WaitTicks { get; }
    public int DiveTicks { get; }
    /// <summary>The climb's top over the ground and its height.</summary>
    public FixVec2 Top { get; }
    public Fix TopHeight { get; }
    /// <summary>Where the dive starts (at <see cref="TopHeight"/>).</summary>
    public FixVec2 Reentry { get; }

    public int Duration => ClimbTicks + WaitTicks + DiveTicks;

    public BallisticPath(FixVec2 from, Fix fromHeight, FixVec2 to, Fix toHeight, Fix speed, bool ramp, int pitch)
    {
        From = from;
        FromHeight = fromHeight;
        To = to;
        ToHeight = toHeight;
        Speed = speed > Fix.Zero ? speed : Fix.FromRatio(1, 8);
        Ramp = ramp;
        var ground = to - from;
        var distance = ground.Length;
        TopHeight = Fix.Min(fromHeight + ClimbHeight, Fix.Max(Ceiling, fromHeight));
        var rise = TopHeight - fromHeight;

        // The climb leans towards the aim at the launch pitch, steepened so that the top lies a cell short of the aim at least.
        pitch = System.Math.Clamp(pitch, MinPitch, Vertical);
        var sin = BinaryAngle.Sin(pitch);
        var cos = BinaryAngle.Cos(pitch);
        var lean = sin > Fix.Zero ? rise * cos / sin : Fix.Zero;
        var room = Fix.Max(distance - Fix.One, Fix.Zero);
        if (lean > room)
        {
            lean = room;
            pitch = System.Math.Clamp(BinaryAngle.Atan2(rise, Fix.Max(room, Fix.FromRaw(1))), MinPitch, Vertical);
            sin = BinaryAngle.Sin(pitch);
        }

        Pitch = pitch;
        var direction = distance > Fix.Zero ? new FixVec2(ground.X / distance, ground.Y / distance) : FixVec2.Zero;
        Top = from + direction * lean;
        var climbPath = sin > Fix.Zero ? rise / sin : rise;
        ClimbTicks = System.Math.Max(TicksToCover(climbPath, Speed, ramp), 1);

        // The hidden wait: on at Speed over the ground until the re-entry point (top − aim height) / tan 61.875° before the aim.
        var run = (TopHeight - toHeight) * DiveRun;
        var left = Fix.Max(distance - lean, Fix.Zero);
        if (run >= left)
        {
            Reentry = Top;
            WaitTicks = 0;
        }
        else
        {
            Reentry = to - direction * run;
            WaitTicks = ((left - run) / Speed).FloorToInt();
        }

        // The dive is flown at Speed in space (0x4A08A0 sets the velocity to Speed × the sine and cosine of the dive's pitch), so
        // its time is the true length over Speed: the exact integer square root, not the octagonal measure of the other flights.
        var drop = toHeight - TopHeight;
        var dive = Fix.Sqrt((to - Reentry).LengthSquared + drop * drop);
        DiveTicks = System.Math.Max((dive / Speed).FloorToInt(), 1);
    }

    /// <summary>Ticks a climb of <paramref name="path"/> cells takes (with the speed-up of type 7).</summary>
    private static int TicksToCover(Fix path, Fix speed, bool ramp)
    {
        if (!ramp)
            return Ceil(path / speed);
        // n × (n + 1) / 60 × speed covers the ramp's first n ticks.
        var rampPath = speed * Fix.FromRatio(RampTicks * (RampTicks + 1), 2 * RampTicks);
        if (path > rampPath)
            return RampTicks + Ceil((path - rampPath) / speed);
        for (var n = 1; n <= RampTicks; n++)
        {
            if (speed * Fix.FromRatio(n * (n + 1), 2 * RampTicks) >= path)
                return n;
        }

        return RampTicks;
    }

    private static int Ceil(Fix value) => (int)((value.Raw + Fix.OneRaw - 1) >> Fix.FractionBits);

    /// <summary>Distance along the climb after <paramref name="tick"/> ticks.</summary>
    private Fix Climbed(int tick)
    {
        if (!Ramp)
            return Speed * tick;
        var n = System.Math.Min(tick, RampTicks);
        return Speed * Fix.FromRatio(n * (n + 1), 2 * RampTicks) + Speed * System.Math.Max(tick - RampTicks, 0);
    }

    /// <summary>Whether the missile is hidden at <paramref name="tick"/> (the wait at the top: not drawn, not interceptable).</summary>
    public bool IsHidden(int tick) => tick > ClimbTicks && tick <= ClimbTicks + WaitTicks;

    /// <summary>Whether it is diving at <paramref name="tick"/> (when anti-missile weapons may take it).</summary>
    public bool IsDiving(int tick) => tick > ClimbTicks + WaitTicks;

    /// <summary>Position over the ground and height at <paramref name="tick"/> ticks after launch.</summary>
    public (FixVec2 Position, Fix Height) At(int tick)
    {
        if (tick <= ClimbTicks)
        {
            var fraction = Fix.Min(Climbed(System.Math.Max(tick, 0)) * BinaryAngle.Sin(Pitch) / Fix.Max(TopHeight - FromHeight, Fix.FromRaw(1)), Fix.One);
            return (From + (Top - From) * fraction, FromHeight + (TopHeight - FromHeight) * fraction);
        }

        if (tick <= ClimbTicks + WaitTicks)
        {
            var fraction = Fix.FromRatio(tick - ClimbTicks, System.Math.Max(WaitTicks, 1));
            return (Top + (Reentry - Top) * fraction, TopHeight);
        }

        var dived = Fix.FromRatio(System.Math.Min(tick - ClimbTicks - WaitTicks, DiveTicks), DiveTicks);
        return (Reentry + (To - Reentry) * dived, TopHeight + (ToHeight - TopHeight) * dived);
    }
}
