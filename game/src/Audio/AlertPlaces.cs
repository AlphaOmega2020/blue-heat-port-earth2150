using Earth2150.Simulation;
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
/// <item>A place is forgotten 30 game seconds after its alert (0x473420 sets the counter, 0x46DF20 counts it down each
/// tick and empties the slot).</item>
/// <item>The first press shows the newest place. Each further press shows the one before it, going round after three and
/// passing over empty slots (0x485C70).</item>
/// <item>Only a new alert starts again at the newest place. Moving the camera in between does not.</item>
/// </list>
/// The ring belongs to the player, not to a world, so a campaign game's two worlds share one. Times are ticks of one clock.
/// Presentation only, engine-free (tests/Earth2150.Controls.Tests links this file).
/// </summary>
public sealed class AlertPlaces
{
    public const int Capacity = 3;

    /// <summary>How long a place is remembered: 30 game seconds.</summary>
    public const int LifetimeTicks = 30 * SimWorld.TicksPerSecond;

    private readonly (AlertPlace Place, int Since)?[] _slots = new (AlertPlace Place, int Since)?[Capacity];
    /// <summary>The slot the next alert goes to; the newest place is in the one before it.</summary>
    private int _next;
    /// <summary>The slot shown last, and the place that was the newest when the presses started there.</summary>
    private int _shown;
    private AlertPlace? _startedAt;

    /// <summary>The newest place still remembered at <paramref name="tick"/>, or null.</summary>
    public AlertPlace? Newest(int tick) => At(Before(_next), tick);

    /// <summary>An alert at <paramref name="place"/>.</summary>
    public void Add(AlertPlace place, int tick)
    {
        if (Newest(tick) == place)
            return;
        _slots[_next] = (place, tick);
        _next = (_next + 1) % Capacity;
    }

    /// <summary>The jump key was pressed: the place to show now, or null when none is remembered.</summary>
    public AlertPlace? Step(int tick)
    {
        // The newest is the last to be forgotten: without it the ring is empty.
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

    private AlertPlace? At(int slot, int tick) => _slots[slot] is { } entry && tick - entry.Since < LifetimeTicks ? entry.Place : null;

    private static int Before(int slot) => slot > 0 ? slot - 1 : Capacity - 1;
}
