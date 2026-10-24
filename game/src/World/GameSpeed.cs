namespace Earth2150.World;

/// <summary>Why the simulation is paused (several reasons may hold at once; it runs again when none is left).</summary>
[Flags]
public enum PauseReason
{
    None = 0,
    /// <summary>The pause key (the original's NumLock).</summary>
    Player = 1,
    /// <summary>Option "Pause im Konstruktionsfenster": the unit designer is open.</summary>
    Designer = 2,
    /// <summary>Option "Pause im Forschungsfenster": a research centre's topics are shown.</summary>
    Research = 4,
}

/// <summary>
/// Game speed and pause of a single-player game, as the original's: the rate is the original's <c>gamerate</c> in ticks
/// per second (default 20, 5..50 in steps of 5: Earth2150.exe 0x65A860 adds 5 up to 50, 0x65A890 takes 5 down to 5,
/// 0x65A8C0 sets 20). The port's simulation always steps 20 ticks per game second
/// (<see cref="Simulation.SimWorld.TicksPerSecond"/>); only how many it steps per real second changes
/// (<see cref="TimeScale"/>), so speed and pause never change what happens, and saves and replays stay exact.
/// Engine-free (tests/Earth2150.Controls.Tests links this file).
/// </summary>
public sealed class GameSpeed
{
    /// <summary>The original's default rate (ticks per real second at 100 %).</summary>
    public const int DefaultRate = 20;
    public const int MinRate = 5;
    public const int MaxRate = 50;
    public const int Step = 5;

    private int _rate = DefaultRate;

    /// <summary>Ticks per real second while running, clamped to <see cref="MinRate"/>..<see cref="MaxRate"/> on the step grid.</summary>
    public int Rate
    {
        get => _rate;
        set => _rate = Clamp(value);
    }

    public PauseReason Reasons { get; private set; }

    public bool Paused => Reasons != PauseReason.None;

    /// <summary>Speed in percent of the original's default (25..250).</summary>
    public int Percent => Rate * 100 / DefaultRate;

    /// <summary>The simulation view's time scale: 0 while paused, else <see cref="Rate"/> / 20.</summary>
    public double TimeScale => Paused ? 0 : (double)Rate / DefaultRate;

    /// <summary>A rate snapped to the step grid and the allowed range.</summary>
    public static int Clamp(int rate) => Math.Clamp((int)Math.Round(rate / (double)Step) * Step, MinRate, MaxRate);

    /// <summary>One step faster (+5); false when already at the top.</summary>
    public bool Faster() => SetRate(Rate + Step);

    /// <summary>One step slower (-5); false when already at the bottom.</summary>
    public bool Slower() => SetRate(Rate - Step);

    /// <summary>Back to 20; false when it already was.</summary>
    public bool Reset() => SetRate(DefaultRate);

    private bool SetRate(int rate)
    {
        var clamped = Clamp(rate);
        if (clamped == _rate)
            return false;
        _rate = clamped;
        return true;
    }

    /// <summary>Sets or clears one pause reason; returns whether <see cref="Paused"/> changed.</summary>
    public bool SetPause(PauseReason reason, bool on)
    {
        var was = Paused;
        Reasons = on ? Reasons | reason : Reasons & ~reason;
        return was != Paused;
    }

    /// <summary>The pause key: toggles the player's pause; returns whether the player's pause is on now.</summary>
    public bool TogglePlayerPause()
    {
        SetPause(PauseReason.Player, !Reasons.HasFlag(PauseReason.Player));
        return Reasons.HasFlag(PauseReason.Player);
    }
}
