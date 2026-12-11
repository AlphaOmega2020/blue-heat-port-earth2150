using Earth2150.Simulation.Math;

namespace Earth2150.Audio;

/// <summary>
/// Where an alert happened: the world (the campaign's home base or the mission area; false in a game with one world),
/// the layer and the spot. The original keeps all three in one coordinate: its worlds share one map plane, and the top
/// bits of the height tell the tunnels from the surface.
/// </summary>
public readonly record struct AlertPlace(bool InBase, int Layer, FixVec2 Position);

/// <summary>
/// The places of the last three alerts, and which of them the jump key (Space, the original's
/// <c>translateShortcutShowLastTalkEvent</c>) shows next. As in the original:
/// <list type="bullet">
/// <item>A place equal to the newest one is not stored again, nor does it live longer for that (Earth2150.exe 0x473420,
/// which every advisor and unit line with a place calls).</item>
/// <item>A place is forgotten 30 seconds of running play after its alert: 0x473420 sets the counter to 30 times the game's
/// ticks per second of that moment (5..50, so 30 seconds at any speed as long as the speed stays the same, not 30 game
/// seconds), and 0x46DF20 counts it down each tick and empties the slot. A pause stops it.</item>
/// <item>The first press shows the newest place. Each further press shows the one before it, going round after three and
/// passing over empty slots (0x485C70). With the newest slot empty it does nothing.</item>
/// <item>The presses start again at the newest place when it differs from the one they started at (a new alert elsewhere).
/// Moving the camera in between does not.</item>
/// </list>
/// One ring for the running level, which a campaign game's two worlds share (the original's belongs to the player and is
/// saved: docs/formats/AUDIO_TEXT.md). Times are ticks of one clock.
/// The speed may change between two alerts, so the newest place may be forgotten before an older one.
/// Presentation only, engine-free (tests/Earth2150.Controls.Tests links this file).
/// </summary>
public sealed class AlertPlaces
{
    public const int Capacity = 3;

    /// <summary>How long a place is remembered: 30 seconds of running play (counted in ticks at the game speed of its alert).</summary>
    public const int LifetimeSeconds = 30;

    private readonly (AlertPlace Place, int Until)?[] _slots = new (AlertPlace Place, int Until)?[Capacity];
    /// <summary>The slot the next alert goes to; the newest place is in the one before it.</summary>
    private int _next;
    /// <summary>The slot shown last, and the place that was the newest when the presses started there.</summary>
    private int _shown;
    private AlertPlace? _startedAt;

    /// <summary>The newest place still remembered at <paramref name="tick"/>, or null.</summary>
    public AlertPlace? Newest(int tick) => At(Before(_next), tick);

    /// <summary>
    /// An alert at <paramref name="place"/>, at <paramref name="tick"/> of a game that runs <paramref name="ticksPerSecond"/>
    /// ticks per real second (the place is forgotten after <see cref="LifetimeSeconds"/> of those).
    /// </summary>
    public void Add(AlertPlace place, int tick, int ticksPerSecond)
    {
        if (Newest(tick) == place)
            return;
        _slots[_next] = (place, tick + LifetimeSeconds * ticksPerSecond);
        _next = (_next + 1) % Capacity;
    }

    /// <summary>The jump key was pressed: the place to show now, or null when none is remembered.</summary>
    public AlertPlace? Step(int tick)
    {
        // As in the original (0x485C70): nothing happens while the newest slot is empty, even if an older place is still
        // remembered (the speed changed in between, so the older one lasts longer).
        if (Newest(tick) is not { } newest)
            return null;
        if (_startedAt != newest)
        {
            _startedAt = newest;
            _shown = Before(_next);
            return newest;
        }

        for (var i = 0; i < Capacity; i++)
        {
            _shown = Before(_shown);
            if (At(_shown, tick) is { } place)
                return place;
        }

        return null; // not reached: the newest place is in one of the slots
    }

    private AlertPlace? At(int slot, int tick) => _slots[slot] is { } entry && tick < entry.Until ? entry.Place : null;

    private static int Before(int slot) => slot > 0 ? slot - 1 : Capacity - 1;
}
