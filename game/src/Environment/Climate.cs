using Godot;

namespace Earth2150.Atmosphere;

/// <summary>Kind of precipitation a weather front brings.</summary>
public enum Precipitation
{
    None,
    Rain,
    Snow,
    /// <summary>Volcanic ash: slow grey flakes (Volcanic and Lava Pits tile sets).</summary>
    Ash,
}

/// <summary>
/// Look and weather of a level, chosen from its tile set. The original names the seven TEREN sets as seasons
/// (campaign <c>SetSeason</c>: 0 winter, 1 early spring, 2 spring, 3 summer, 4 desert, 5 volcanos, 6 lava pits,
/// 7 city ruins, which has no tile set), so the season drives sun path, grading and the random weather.
/// </summary>
/// <param name="Name">Season name (for logs).</param>
/// <param name="SunriseHour">Clock time the sun rises.</param>
/// <param name="SunsetHour">Clock time the sun sets.</param>
/// <param name="NoonElevation">Sun elevation at midday, degrees.</param>
/// <param name="SkyTint">Multiplied into sky, horizon and fog colours.</param>
/// <param name="SunTint">Multiplied into the daylight colour.</param>
/// <param name="Haze">Extra fog density (dust, ash, cold air).</param>
/// <param name="Saturation">Base colour saturation.</param>
/// <param name="Weather">Precipitation of random weather fronts.</param>
/// <param name="WeatherShare">Rough share of game time with a weather front (0 = never).</param>
/// <param name="StormChance">Chance that a rain front is a thunderstorm.</param>
/// <param name="NightGlow">Warm ground glow at night (lava), added to the ambient light.</param>
public sealed record Climate(
    string Name, float SunriseHour, float SunsetHour, float NoonElevation, Color SkyTint, Color SunTint, float Haze, float Saturation,
    Precipitation Weather, float WeatherShare, float StormChance, Color NightGlow)
{
    public static readonly Climate Winter = new("winter", 7.25f, 17.5f, 30f, new Color(0.92f, 0.97f, 1.08f), new Color(1f, 0.97f, 0.95f),
        0.0008f, 0.9f, Precipitation.Snow, 0.4f, 0f, Colors.Black);

    public static readonly Climate EarlySpring = new("early spring", 6.25f, 19f, 45f, new Color(0.96f, 0.99f, 1.03f), Colors.White,
        0.0004f, 0.95f, Precipitation.Rain, 0.35f, 0.15f, Colors.Black);

    public static readonly Climate Spring = new("spring", 5.75f, 20f, 55f, Colors.White, Colors.White,
        0.0002f, 1f, Precipitation.Rain, 0.3f, 0.3f, Colors.Black);

    public static readonly Climate Summer = new("summer", 5.25f, 21f, 62f, new Color(1.01f, 1f, 0.98f), new Color(1f, 0.99f, 0.96f),
        0.0002f, 1.02f, Precipitation.Rain, 0.2f, 0.5f, Colors.Black);

    public static readonly Climate Desert = new("desert", 5.75f, 19.75f, 70f, new Color(1.08f, 1f, 0.88f), new Color(1f, 0.95f, 0.86f),
        0.0012f, 0.95f, Precipitation.None, 0f, 0f, Colors.Black);

    public static readonly Climate Volcanic = new("volcanic", 6.25f, 19.5f, 50f, new Color(1.08f, 0.9f, 0.82f), new Color(1f, 0.88f, 0.76f),
        0.0022f, 0.85f, Precipitation.Ash, 0.3f, 0f, new Color(0.18f, 0.06f, 0.02f));

    public static readonly Climate LavaPits = Volcanic with { Name = "lava pits", Haze = 0.0028f, NightGlow = new Color(0.3f, 0.09f, 0.02f) };

    /// <summary>Climate of a level by its TEREN tile set number (1..7, <see cref="Earth2150.Formats.Lnd.TerrainGrid.TileSet"/>).</summary>
    public static Climate ForTileSet(int tileSet) => tileSet switch
    {
        1 => Winter,
        2 => EarlySpring,
        3 => Spring,
        5 => Desert,
        6 => Volcanic,
        7 => LavaPits,
        _ => Summer,
    };

    /// <summary>Clock time of the sun's highest point.</summary>
    public float NoonHour => (SunriseHour + SunsetHour) / 2f;

    /// <summary>The climate on the game's clock: sunrise and sunset where night sight ends and begins (clock steps 81 and 195 of 256).</summary>
    public Climate OnGameClock() => this with { SunriseHour = 81 * 24f / 256f, SunsetHour = 195 * 24f / 256f };
}
