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
            ring.Add(place, 0);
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
        ring.Add(D, 0);
        Steps(ring, 0, D, C, B, D);
    }

    [Fact]
    public void The_newest_place_again_is_not_stored_twice()
    {
        var ring = With(A, B, B, B);
        Steps(ring, 0, B, A);
        // Nor does it start the presses again: after A comes the older slot that is not empty, B.
        ring.Add(B, 0);
        Steps(ring, 0, B, A);
    }

    [Fact]
    public void An_older_place_again_is_stored_again() => Steps(With(A, B, A), 0, A, B, A, A);

    [Fact]
    public void World_and_layer_are_part_of_the_place()
    {
        AlertPlace surface = At(10), tunnel = At(10, SimWorld.UndergroundLayer), home = At(10, inBase: true);
        Steps(With(surface, tunnel, home), 0, home, tunnel, surface);
    }

    [Fact]
    public void Places_are_forgotten_after_thirty_seconds()
    {
        Assert.Equal(30 * SimWorld.TicksPerSecond, AlertPlaces.LifetimeTicks);
        var ring = new AlertPlaces();
        ring.Add(A, 100);
        ring.Add(B, 200);
        ring.Add(C, 300);
        Steps(ring, 100 + AlertPlaces.LifetimeTicks - 1, C, B, A);
        Steps(ring, 100 + AlertPlaces.LifetimeTicks, C, B, C);
        Steps(ring, 200 + AlertPlaces.LifetimeTicks, C, C);
        Steps(ring, 300 + AlertPlaces.LifetimeTicks, null, null);
        Assert.Null(ring.Newest(300 + AlertPlaces.LifetimeTicks));
    }

    [Fact]
    public void A_repeated_alert_does_not_make_its_place_last_longer()
    {
        var ring = With(A);
        ring.Add(A, AlertPlaces.LifetimeTicks - 1);
        Assert.Null(ring.Step(AlertPlaces.LifetimeTicks));
        // Once forgotten it counts as new.
        ring.Add(A, AlertPlaces.LifetimeTicks);
        Steps(ring, AlertPlaces.LifetimeTicks, A, A);
    }
}
