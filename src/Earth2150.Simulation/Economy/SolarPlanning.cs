namespace Earth2150.Simulation.Economy;

/// <summary>
/// What a computer player weighs about solar power and the batteries that carry a base through the night [port; the
/// original's computer players were not read for it], as plain integer arithmetic: the same on every peer.
/// </summary>
public static class SolarPlanning
{
    /// <summary>Most batteries a base wants for its night.</summary>
    public const int MostBatteries = 8;

    /// <summary>Σ <see cref="SimWorld.DaylightOf"/> over the day's 256 clock steps.</summary>
    private static readonly int DaySum = SumDaylight();

    private static int SumDaylight()
    {
        var sum = 0;
        for (var t = 0; t < 256; t++)
            sum += SimWorld.DaylightOf(t);
        return sum;
    }

    /// <summary>
    /// What solar power of <paramref name="power"/> (nominal) gives on average over a day: the original's daylight table
    /// summed over its 256 steps (<see cref="SimWorld.DaylightOf"/>: 112.4 full steps of 256, about 44 %). Solar power gives none at
    /// night, so a base on it needs that much more by day to fill its batteries.
    /// </summary>
    public static int DailyShare(int power) => (int)((long)power * DaySum / (256 * 100));

    /// <summary>
    /// What solar power of <paramref name="power"/> (nominal) gives on average from now on: the day's average
    /// (<see cref="DailyShare"/>) while the clock runs, and with the clock stopped (<paramref name="dayLengthTicks"/> 0, the
    /// day/night cycle off) the daylight now (<paramref name="daylightNow"/>, <see cref="SimWorld.SolarDaylight"/>, percent),
    /// which then never changes: all of it by a frozen day, none by a frozen night.
    /// </summary>
    public static int ExpectedShare(int power, int dayLengthTicks, int daylightNow) =>
        dayLengthTicks == 0 ? (int)((long)power * System.Math.Clamp(daylightNow, 0, 100) / 100) : DailyShare(power);

    /// <summary>
    /// Whether a new building gives power at all from now on: any other than solar power does, solar power does unless the
    /// clock is stopped (<paramref name="dayLengthTicks"/> 0) at a night (<paramref name="daylightNow"/> 0): nothing built then
    /// can change it, so a computer player does not order solar cells or solar plants for it.
    /// </summary>
    public static bool GivesPower(bool solar, int dayLengthTicks, int daylightNow) =>
        !solar || ExpectedShare(100, dayLengthTicks, daylightNow) > 0;

    /// <summary>
    /// Whether the computer player wants more power for the day's average to cover its need: the nominal power is enough
    /// (<paramref name="produced"/> reaches <paramref name="needed"/> + 50) but what the day averages (<paramref name="daily"/>)
    /// is not, so the batteries would not fill. Never with the clock stopped (<paramref name="dayLengthTicks"/> 0): there is no
    /// night to bridge, <paramref name="daily"/> is then only the output of now, and a frozen night's lack is no reason for
    /// more plants that give nothing.
    /// </summary>
    public static bool WantsDailyPower(int produced, int daily, int needed, int dayLengthTicks) =>
        dayLengthTicks != 0 && produced >= needed + 50 && daily < needed + 50;

    /// <summary>
    /// The power a computer player compares its need with when it wants a plant at all: the nominal power
    /// (<paramref name="produced"/>) while the clock runs, whose batteries carry the dark steps, but with the clock stopped
    /// (<paramref name="dayLengthTicks"/> 0) what the cells give now (<paramref name="daily"/>, which is then the output of the
    /// frozen daylight, <see cref="ExpectedShare"/>): a dawn or dusk that never ends would otherwise look like enough power at
    /// its nominal 1,000 against a need of 600 while the cells give 500.
    /// </summary>
    public static int SupplyToPlanWith(int produced, int daily, int dayLengthTicks) =>
        dayLengthTicks == 0 ? daily : produced;

    /// <summary>
    /// Batteries a base on solar power wants for the night: the energy its buildings need beyond its other plants' power
    /// (<paramref name="needed"/> against <paramref name="produced"/>, of which <paramref name="solar"/> is the cells' nominal
    /// power) over a day at <paramref name="dayLengthTicks"/>, through the dark steps and the dawn and dusk ramps where the
    /// cells give less than the need (<see cref="SimWorld.SolarShortfall"/>), in batteries of <paramref name="capacity"/>
    /// (<see cref="SimWorld.BatteryCapacityOf"/>), at most <paramref name="max"/>. A stopped clock (0 ticks of day) wants none:
    /// there is no night to bridge by day, and a battery is never charged by a frozen night.
    /// </summary>
    public static int BatteriesWanted(int needed, int produced, int solar, int capacity, int dayLengthTicks,
        int max = MostBatteries)
    {
        if (solar <= 0 || dayLengthTicks == 0)
            return 0;
        var beyondOthers = needed - (produced - solar); // what the cells alone have to cover
        if (beyondOthers <= 0)
            return 0;
        var each = (long)System.Math.Max(capacity, 1);
        var energy = SimWorld.SolarShortfall(beyondOthers, solar, dayLengthTicks);
        return (int)System.Math.Min((energy + each - 1) / each, max);
    }
}
