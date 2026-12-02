using Earth2150.Simulation.Economy;
using Xunit;

namespace Earth2150.Simulation.Tests;

/// <summary>
/// What a computer player plans for a base on solar power (SolarPlanning, used by AiPlayer.Power and AiPlayer.Economy): the
/// batteries for the night and the average of a cell over a day.
/// </summary>
public class SolarPlanningTests
{
    // One battery holds a day's worth of 500 power at the original's day (SimWorld.BatteryCapacityOf): 8,192,000.
    private const int Capacity = 500 * SimWorld.TicksPerDay;

    // 26 cells of 100 against a need of 1050: SolarShortfall is 8,548,736 over one day (PowerNetworkTests).
    private static int Wanted(int needed = 1050, int produced = 2600, int solar = 2600, int capacity = Capacity,
        int dayLength = SimWorld.TicksPerDay, int max = 8) =>
        SolarPlanning.BatteriesWanted(needed, produced, solar, capacity, dayLength, max);

    [Fact]
    public void A_shortfall_a_little_over_one_battery_rounds_up_to_two()
    {
        Assert.Equal(8_548_736, SimWorld.SolarShortfall(1050, 2600, SimWorld.TicksPerDay));
        Assert.Equal(2, Wanted());
        // The edge of the rounding: a capacity of exactly the shortfall is one battery, one unit less needs a second.
        Assert.Equal(1, Wanted(capacity: 8_548_736));
        Assert.Equal(2, Wanted(capacity: 8_548_735));
    }

    [Fact]
    public void Other_plants_reduce_the_want()
    {
        // 500 of the need are covered by a plant that is not solar: the cells alone cover 550.
        var shortfall = SimWorld.SolarShortfall(550, 2600, SimWorld.TicksPerDay);
        const int capacity = 2_000_000;
        var expected = (int)((shortfall + capacity - 1) / capacity);
        Assert.Equal(5, Wanted(capacity: capacity)); // 8,548,736 over 2,000,000
        Assert.Equal(expected, Wanted(produced: 2600 + 500, capacity: capacity));
        Assert.True(expected < 5);
    }

    [Fact]
    public void A_need_the_other_plants_cover_wants_no_battery()
    {
        Assert.Equal(0, Wanted(needed: 500, produced: 2600 + 500));
        Assert.Equal(0, Wanted(needed: 500, produced: 2600 + 600)); // more than needed
        Assert.Equal(0, Wanted(needed: 0));
        // Also with the clock stopped.
        Assert.Equal(0, Wanted(needed: 500, produced: 2600 + 500, dayLength: 0));
    }

    [Fact]
    public void A_base_without_solar_power_wants_no_battery()
    {
        Assert.Equal(0, Wanted(produced: 1000, solar: 0));
        Assert.Equal(0, Wanted(produced: 1000, solar: -5));
        Assert.Equal(0, Wanted(produced: 1000, solar: 0, dayLength: 0));
    }

    [Fact]
    public void The_want_is_capped_at_eight_or_the_limit_given()
    {
        Assert.Equal(8, Wanted(capacity: 1));
        Assert.Equal(8, Wanted(capacity: 1_000_000)); // 9 would be needed
        Assert.Equal(3, Wanted(capacity: 1, max: 3));
        Assert.Equal(8, SolarPlanning.MostBatteries);
        Assert.Equal(8, Wanted(capacity: 0)); // a capacity of nothing counts as 1
    }

    [Fact]
    public void A_stopped_clock_wants_no_battery()
    {
        // A frozen day needs no night bridged and a frozen night never charges a battery: the plan is generation.
        Assert.Equal(0, Wanted(dayLength: 0));
        Assert.Equal(2, Wanted()); // the same base with the clock running
    }

    [Fact]
    public void A_stopped_clock_expects_the_daylight_it_stopped_at_and_a_running_one_the_days_average()
    {
        // 5 cells of 100 by a frozen full day give 500 (the day's average would count 219), by a frozen night none.
        Assert.Equal(500, SolarPlanning.ExpectedShare(500, 0, 100));
        Assert.Equal(219, SolarPlanning.DailyShare(500));
        Assert.Equal(0, SolarPlanning.ExpectedShare(500, 0, 0));
        Assert.Equal(20, SolarPlanning.ExpectedShare(500, 0, 4)); // a frozen dawn: 4 %
        Assert.Equal(0, SolarPlanning.ExpectedShare(0, 0, 100));
        Assert.Equal(1, SolarPlanning.ExpectedShare(1, 0, 100));
        Assert.Equal(0, SolarPlanning.ExpectedShare(1, 0, 99)); // integer arithmetic, cut
        Assert.Equal(2_000_000_000, SolarPlanning.ExpectedShare(2_000_000_000, 0, 100)); // no overflow in the product
        // A running clock takes the day's average whatever the daylight is now.
        Assert.Equal(SolarPlanning.DailyShare(500), SolarPlanning.ExpectedShare(500, SimWorld.TicksPerDay, 100));
        Assert.Equal(SolarPlanning.DailyShare(500), SolarPlanning.ExpectedShare(500, 32768, 0));
    }

    [Fact]
    public void A_stopped_clock_at_night_wants_no_solar_generation()
    {
        // A frozen night: a new cell or solar plant would give nothing, anything else still gives its power.
        Assert.False(SolarPlanning.GivesPower(solar: true, dayLengthTicks: 0, daylightNow: 0));
        Assert.True(SolarPlanning.GivesPower(solar: false, dayLengthTicks: 0, daylightNow: 0));
        // A frozen dawn or day, and a running clock at any hour, give solar power.
        Assert.True(SolarPlanning.GivesPower(solar: true, dayLengthTicks: 0, daylightNow: 4));
        Assert.True(SolarPlanning.GivesPower(solar: true, dayLengthTicks: 0, daylightNow: 100));
        Assert.True(SolarPlanning.GivesPower(solar: true, dayLengthTicks: SimWorld.TicksPerDay, daylightNow: 0));
    }

    [Fact]
    public void A_stopped_clock_never_wants_power_for_the_days_average()
    {
        // Enough nominal power (2600 against 1500 + 50) but a frozen night's output of 0 is under the need: no more power.
        Assert.False(SolarPlanning.WantsDailyPower(2600, 0, 1500, 0));
        Assert.False(SolarPlanning.WantsDailyPower(2600, 1000, 1500, 0));
        // The same base with the clock running wants it while the day's average (1141 of the 2600) is under the need.
        Assert.True(SolarPlanning.WantsDailyPower(2600, SolarPlanning.DailyShare(2600), 1500, SimWorld.TicksPerDay));
        // Not with the average above the need, nor with the nominal power still short (that rule is another).
        Assert.False(SolarPlanning.WantsDailyPower(2600, 1600, 1500, SimWorld.TicksPerDay));
        Assert.False(SolarPlanning.WantsDailyPower(1100, 500, 1500, SimWorld.TicksPerDay));
    }

    [Fact]
    public void A_stopped_clock_at_a_partial_daylight_plans_with_what_the_cells_give()
    {
        // 10 cells of 100 (nominal 1000) at a frozen 50 % dawn give 500: against a need of 600 + 50 that is short.
        var daily = SolarPlanning.ExpectedShare(1000, 0, 50);
        Assert.Equal(500, daily);
        Assert.Equal(500, SolarPlanning.SupplyToPlanWith(1000, daily, 0));
        Assert.True(SolarPlanning.SupplyToPlanWith(1000, daily, 0) < 600 + 50);
        // The same base with the clock running plans with the nominal power (its batteries carry the dark steps).
        Assert.Equal(1000, SolarPlanning.SupplyToPlanWith(1000, SolarPlanning.DailyShare(1000), SimWorld.TicksPerDay));
        Assert.Equal(1000, SolarPlanning.SupplyToPlanWith(1000, 0, 32768));
        // Power that is not solar gives its nominal power whatever the clock does (daily equals produced).
        Assert.Equal(800, SolarPlanning.SupplyToPlanWith(800, 800, 0));
        // A frozen night gives none.
        Assert.Equal(0, SolarPlanning.SupplyToPlanWith(1000, SolarPlanning.ExpectedShare(1000, 0, 0), 0));
    }

    [Fact]
    public void A_cell_gives_a_share_of_its_power_over_a_day()
    {
        // Σ DaylightOf over the 256 steps is 11,240: the dawn ramp 1,300 (steps 71-95), 85 full steps (96-180) and the dusk
        // ramp 1,440 (181-209). 100 × 11,240 / 25,600 = 43.9, cut to 43.
        Assert.Equal(43, SolarPlanning.DailyShare(100));
        Assert.Equal(11_240, SolarPlanning.DailyShare(25_600));
        Assert.Equal(0, SolarPlanning.DailyShare(0));
        Assert.Equal(0, SolarPlanning.DailyShare(2)); // 0.87
        Assert.Equal(1_124_000, SolarPlanning.DailyShare(2_560_000)); // no overflow in the product
    }
}
