// (Namespace "Atmosphere": a namespace called Environment would shadow System.Environment and Godot.Environment
// for all code under Earth2150.)
namespace Earth2150.Atmosphere;

/// <summary>
/// Player-facing environment options. Static so an options menu can bind to them directly; the
/// <see cref="EnvironmentController"/> reads them every frame, so changes apply immediately.
/// Command-line overrides for tests (<c>--time=HH[:MM]</c>, <c>--daynight=off</c>, <c>--day-length=MIN</c>,
/// <c>--weather=clear|rain|snow|storm|ash|random</c>) are parsed by the controller and only affect that run.
/// </summary>
public static class EnvironmentSettings
{
    /// <summary>
    /// Time of day advances with the simulation. Off: the game's clock stops at the time it shows (SimWorld.SetDayLength(0),
    /// sent by World.DayClockSync; <c>--time</c> sets that time at the start), and so does the solar power's daylight; scenes
    /// without a world keep the sky at <see cref="StartHour"/>.
    /// </summary>
    public static bool DayNightCycle { get; set; } = true;

    /// <summary>Real minutes for a full 24-hour day at normal game speed (pause and speed follow the simulation).</summary>
    public static float DayLengthMinutes { get; set; } = 16384f / 20f / 60f; // the original's day (Menu.GameSettings.OriginalDayMinutes)

    /// <summary>Clock time (hours, 0..24) when a game starts: mid-morning, so a typical match reaches dusk and night.</summary>
    public static float StartHour { get; set; } = 10f;

    /// <summary>Random weather from the level's climate (rain, snow, storms, ash). Mission-script weather always plays.</summary>
    public static bool RandomWeather { get; set; } = true;

    /// <summary>Precipitation particles (rain, snow, ash). Off keeps the grading, sounds and lightning only.</summary>
    public static bool WeatherParticles { get; set; } = true;

    /// <summary>Rain and wind loops and thunder (the original's option "Wettergeräusche"). Off fades them out.</summary>
    public static bool WeatherSounds { get; set; } = true;

    /// <summary>
    /// Weather systems (fronts, thunderstorm cells, squalls, dust storms, ash plumes, fog banks) drift across the map and
    /// the ground gets wet or snowy only where they pass. Off: one weather state for the whole map (the old behaviour).
    /// </summary>
    public static bool WeatherSystems { get; set; } = true;

    /// <summary>Drifting cloud layer: shadows on the ground, units and water, and wisps of cloud when zoomed far out.</summary>
    public static bool Clouds { get; set; } = true;

    /// <summary>
    /// Ground fog by time of day (thick at dawn and in the morning, clear at midday, a haze in the evening) and weather
    /// (snow, rain, fog banks, dust): distant land fades out while the area round the camera's focus stays clear.
    /// </summary>
    public static bool GroundFog { get; set; } = true;

    /// <summary>Headlights, building lights and their flares at dusk and night.</summary>
    public static bool UnitLights { get; set; } = true;

    /// <summary>Most real (light-casting) unit and building lights active at once, nearest to the camera first; flares are not capped.</summary>
    public static int MaxUnitLights { get; set; } = 40;
}
