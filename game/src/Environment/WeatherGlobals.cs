namespace Earth2150.Atmosphere;

/// <summary>
/// Global shader uniforms of the weather (declared in <c>project.godot</c> under <c>[shader_globals]</c>, set every frame
/// by <see cref="EnvironmentController"/> and <see cref="WeatherMap"/>). Any material may read them with
/// <c>global uniform ...</c>; <c>res://shaders/weather.gdshaderinc</c> has ready-made helpers (local wetness, snow,
/// rain, cloud shadow). World units are cells: Godot X/Z = map cell coordinates, Y = height.
/// <list type="bullet">
/// <item><c>weather_rain</c>, <c>weather_wetness</c>, <c>weather_snow_cover</c> (float 0..1), <c>weather_wind</c> (vec2,
/// cells per second): the weather at the camera's focus (the old map-wide values). Unit and building materials use the
/// wetness through <c>GameAssets.SetWetness</c>.</item>
/// <item><c>weather_map</c> (sampler2D, RGBA8, linear filtered, clamp at the border): the local weather over the map and
/// a margin around it. R = ground wetness, G = snow cover, B = precipitation falling now (rain, snow or ash intensity),
/// A = cloud density (0 clear .. 1 storm). Wetness and snow build up and dry/melt where systems pass, so the ground
/// under a passing storm gets wet while elsewhere stays dry. With "Neues Wetter" off (or no level) every texel holds
/// the focus values, so readers need no special case.</item>
/// <item><c>weather_map_rect</c> (vec4): xy = world X/Z of the map texture's corner (uv 0,0), zw = its size in world units.
/// <c>uv = (world.xz - rect.xy) / rect.zw</c>. It covers the playable map plus <see cref="WeatherMap.MarginCells"/> on
/// every side, so generated land beyond the map edge (outskirts) gets local weather too; beyond that it clamps.</item>
/// <item><c>cloud_noise</c> (sampler2D, RG8, tileable, repeat): R = cloud shape (low frequency), G = detail.</item>
/// <item><c>cloud_offset</c> (vec2): how far the clouds have drifted (cells), a pure function of game time and wind.</item>
/// <item><c>cloud_layer</c> (vec4): x = cloud base altitude (world Y), y = noise repeats per cell, z = cloud shadow
/// strength now (0 without direct light or with the "Wolken" option off), w = visible cloud opacity (0 = off).</item>
/// <item><c>cloud_sun</c> (vec3): unit vector towards the sun (or moon) for projecting cloud shadows.</item>
/// <item><c>env_daylight</c> (float 0..1): how much daylight there is (0 night .. 1 day, sun elevation based, dimmed by
/// overcast at the focus), e.g. for tinting mist or fog of war by the time of day.</item>
/// <item><c>env_sky_color</c> (vec3, linear): the current horizon/fog colour of the sky, weather included.</item>
/// <item><c>lamp_light</c> and <c>lamp_light_on</c> (sampler2D, RGBA8 holding the original's gamma-space light factor,
/// linear filtered, clamp), <c>lamp_light_rect</c> (vec4, as <c>weather_map_rect</c>) and <c>lamp_light_strength</c>
/// (vec2, the strengths of the two maps, 0 while a map holds no pool): the pools that building lamps throw on the ground, one texel
/// per terrain vertex (<see cref="Atmosphere.LampLight"/>, set by <see cref="UnitLights"/>); <c>lamp_light</c> holds
/// those of buildings whose lights are on automatic, scaled by <c>strength.x</c>: the port's darkness (night with its dawn
/// and dusk fade, or the gloom of heavy weather at the camera, at most 0.7, so by day in a storm too; the original's
/// automatic lamps follow the time of day, and are on underground, not the weather), <c>lamp_light_on</c> those of
/// buildings whose lights are switched on, scaled by <c>strength.y</c>: the darkness, at least the lights-on strength, by
/// day too (both strengths over the exposure; buildings whose lights are off are in neither map). The terrain turns both into linear light, keeps the
/// brighter and adds <c>albedo × light</c> as emission.</item>
/// </list>
/// Cloud shadows, visible clouds and fog banks are drawn by a full-screen pass (<see cref="WeatherPass"/>, over the
/// fog of war) on everything with depth: terrain, water beds, units, buildings, and any outer terrain. Other materials
/// need nothing for them; wetness and snow must be read by each material (terrain and water do).
/// </summary>
public static class WeatherGlobals
{
    public const string Rain = "weather_rain";
    public const string Wetness = "weather_wetness";
    public const string SnowCover = "weather_snow_cover";
    public const string Wind = "weather_wind";
    public const string Map = "weather_map";
    public const string MapRect = "weather_map_rect";
    public const string CloudNoise = "cloud_noise";
    public const string CloudOffset = "cloud_offset";
    public const string CloudLayer = "cloud_layer";
    public const string CloudSun = "cloud_sun";
    public const string Daylight = "env_daylight";
    public const string SkyColor = "env_sky_color";
    public const string LampLight = "lamp_light";
    public const string LampLightOn = "lamp_light_on";
    public const string LampLightRect = "lamp_light_rect";
    public const string LampLightStrength = "lamp_light_strength";

    /// <summary>Shader include with the helpers (<c>#include "res://shaders/weather.gdshaderinc"</c>).</summary>
    public const string Include = "res://shaders/weather.gdshaderinc";
}
