using Earth2150.Audio;
using Earth2150.Simulation;
using Earth2150.Simulation.Math;
using Xunit;

namespace Earth2150.Controls.Tests;

/// <summary>The places Space goes through (<see cref="AlertPlaces"/>): order, going round, empty slots, duplicates, the 30 seconds.</summary>
public class AlertPlacesTests
{
    private static readonly AlertPlace A = At(10), B = At(20), C = At(30), D = At(40);

    private static AlertPlace At(int cell, int layer = SimWorld.SurfaceLayer, bool inBase = false) => new(inBase, layer, FixVec2.CellCenter(cell, cell));

    private static AlertPlaces With(params AlertPlace[] places)
    {
        var ring = new AlertPlaces();
        foreach (var place in places)
            ring.Add(place, 0, SimWorld.TicksPerSecond);
        return ring;
    }

    private static void Steps(AlertPlaces ring, int tick, params AlertPlace?[] expected)
    {
        foreach (var place in expected)
            Assert.Equal(place, ring.Step(tick));
    }

    [Fact]
    public void Nothing_to_show_without_an_alert()
    {
        var ring = new AlertPlaces();
        Assert.Null(ring.Newest(0));
        Steps(ring, 0, null, null);
    }

    [Fact]
    public void Presses_go_back_from_the_newest_and_round_after_three() => Steps(With(A, B, C), 0, C, B, A, C, B, A, C);

    [Fact]
    public void Only_the_last_three_are_kept() => Steps(With(A, B, C, D), 0, D, C, B, D);

    [Fact]
    public void Empty_slots_are_passed_over()
    {
        Steps(With(A), 0, A, A, A);
        Steps(With(A, B), 0, B, A, B, A);
    }

    [Fact]
    public void A_new_alert_starts_again_at_the_newest()
    {
        var ring = With(A, B, C);
        Steps(ring, 0, C, B);
        ring.Add(D, 0, SimWorld.TicksPerSecond);
        Steps(ring, 0, D, C, B, D);
    }

    [Fact]
    public void The_newest_place_again_is_not_stored_twice()
    {
        var ring = With(A, B, B, B);
        Steps(ring, 0, B);
        // Nor does it start the presses again: they go on to A.
        ring.Add(B, 0, SimWorld.TicksPerSecond);
        Steps(ring, 0, A, B, A);
    }

    [Fact]
    public void An_older_place_again_is_stored_again() => Steps(With(A, B, A), 0, A, B, A, A);

    [Fact]
    public void World_and_layer_are_part_of_the_place()
    {
        AlertPlace surface = At(10), tunnel = At(10, SimWorld.UndergroundLayer), home = At(10, inBase: true);
        Steps(With(surface, tunnel, home), 0, home, tunnel, surface);
        // Neighbours that differ in one of the two only are not the same place again.
        Steps(With(surface, home), 0, home, surface);
        Steps(With(surface, tunnel), 0, tunnel, surface);
    }

    [Fact]
    public void Places_are_forgotten_after_thirty_seconds()
    {
        const int Lifetime = AlertPlaces.LifetimeSeconds * SimWorld.TicksPerSecond;
        Assert.Equal(30, AlertPlaces.LifetimeSeconds);
        var ring = new AlertPlaces();
        ring.Add(A, 100, SimWorld.TicksPerSecond);
        ring.Add(B, 200, SimWorld.TicksPerSecond);
        ring.Add(C, 300, SimWorld.TicksPerSecond);
        Steps(ring, 100 + Lifetime - 1, C, B, A);
        Steps(ring, 100 + Lifetime, C, B, C);
        Steps(ring, 200 + Lifetime, C, C);
        Steps(ring, 300 + Lifetime, null, null);
        Assert.Null(ring.Newest(300 + Lifetime));
    }

    [Fact]
    public void A_place_lasts_thirty_seconds_at_the_game_rate_of_its_alert()
    {
        // 30 seconds of running play: 1500 ticks at 50 ticks per second, 150 at 5 (0x473420).
        var fast = new AlertPlaces();
        fast.Add(A, 0, 50);
        Assert.Equal(A, fast.Newest(1499));
        Assert.Null(fast.Newest(1500));
        var slow = new AlertPlaces();
        slow.Add(A, 0, 5);
        Assert.Equal(A, slow.Newest(149));
        Assert.Null(slow.Newest(150));
    }

    [Fact]
    public void The_newest_place_forgotten_before_an_older_one_shows_nothing()
    {
        // The speed went down between the alerts: B (alerted at 20 ticks per second) is forgotten at 600, A (at 50) at 1500.
        var ring = new AlertPlaces();
        ring.Add(A, 0, 50);
        ring.Add(B, 0, 20);
        Steps(ring, 599, B, A);
        Steps(ring, 600, null, null); // as in the original, Space does nothing while the newest slot is empty
        Assert.Null(ring.Newest(1000));
        // The older place is not lost: behind a new alert the presses reach it again, past the empty slot.
        ring.Add(C, 1000, 20);
        Steps(ring, 1000, C, A, C);
    }

    [Fact]
    public void A_repeated_alert_does_not_make_its_place_last_longer()
    {
        const int Lifetime = AlertPlaces.LifetimeSeconds * SimWorld.TicksPerSecond;
        var ring = With(A);
        ring.Add(A, Lifetime - 1, SimWorld.TicksPerSecond);
        Assert.Null(ring.Step(Lifetime));
        // Once forgotten it counts as new.
        ring.Add(A, Lifetime, SimWorld.TicksPerSecond);
        Steps(ring, Lifetime, A, A);
    }
}
