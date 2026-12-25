using System.Globalization;
using Earth2150.Camera;
using Earth2150.Formats.Lnd;
using Earth2150.Mission;
using Earth2150.Simulation;
using Earth2150.World;
using Godot;

namespace Earth2150.Atmosphere;

/// <summary>
/// Owns the scene's WorldEnvironment (sky, ambient light, fog, tonemapping, grading) and its directional light, and
/// runs the day/night cycle, weather (<see cref="WeatherSystem"/>) and night lights (<see cref="UnitLights"/>).
/// The clock runs on simulation ticks (<see cref="SimulationView"/>), so pause and game speed apply; one game day takes
/// <see cref="EnvironmentSettings.DayLengthMinutes"/>. The level's tile set picks the <see cref="Climate"/>; mission
/// scripts add weather through <see cref="OnMissionRequest"/>. Reachable as <see cref="Instance"/>.
/// <para>On the game's clock (<see cref="OnGameClock"/>: every game): the sky shows the simulation's clock (SimWorld.Rules,
/// moved by scripts' <c>SetTime</c>) instead of its own, and the sun rises and sets where night sight ends and begins (clock
/// steps 81 and 195, 07:35 and 18:17). The options' day length and cycle switch, <c>--day-length</c>, <c>--daynight</c> and
/// <c>--time</c> reach that clock as a command (<see cref="WantedDayLengthTicks"/>, World.DayClockSync), so the solar
/// power follows the sky; the start hour and the campaign's <see cref="ContinueDay"/> do not apply (the clock starts at
/// the original's 09:00, a campaign's at 12:00, and the campaign's worlds carry it).</para>
/// <para>Test arguments (after "--"): <c>--time=HH[:MM]</c> start time, <c>--daynight=off</c> freezes the clock,
/// <c>--day-length=MIN</c>, <c>--weather=clear|rain|snow|storm|ash|random</c> (map-wide) or
/// <c>--weather=front|thunder|squall|dust|plume|fog</c> (one weather system that reaches the camera's focus after
/// <c>--weather-delay=S</c> weather seconds, default 40), <c>--weather-speed=K</c> (the weather clock runs K times faster,
/// for captures), and <c>--clouds</c>, <c>--weather-systems</c>, <c>--ground-fog</c> <c>=on|off</c> (override the options).</para>
/// <para>Global shader parameters (declared in project.godot) for materials that want weather: <c>weather_rain</c>
/// (0..1 now), <c>weather_wetness</c> (0..1, dries slowly), <c>weather_snow_cover</c> (0..1, builds while snowing)
/// and <c>weather_wind</c> (vec2, cells per second).</para>
/// </summary>
public partial class EnvironmentController : Node3D
{
    public static EnvironmentController? Instance { get; private set; }

    /// <summary>The ambient light's share of the sky at fill factor 1 (the QA's daylight checks read it).</summary>
    internal const float SkyContribution = 0.55f;
    private readonly Dictionary<string, string> _args = new(StringComparer.OrdinalIgnoreCase);
    private Godot.Environment _environment = null!;
    private ProceduralSkyMaterial _sky = null!;
    private DirectionalLight3D _sun = null!, _flash = null!;
    private WeatherSystem _weather = null!;
    private UnitLights _lights = null!;
    /// <summary>The night lights of units and buildings (PerfBench reads their counts).</summary>
    internal UnitLights Lights => _lights;
    private SimulationView? _view;
    private Color _appliedSkyTop, _appliedHorizon;
    private double _lastGameSeconds;
    private float _hour, _wetness, _snowCover;
    private bool _frozen;
    private (Vector3 Explored, Vector3 Unexplored)? _fogTints;
    private float _fogLift = -1f;
    private string? _forcedWeather;
    private float? _dayLengthOverride;
    /// <summary>The longest <c>--day-length</c> in real minutes (SimWorld.MaxDayLengthTicks).</summary>
    private const float MaxDayLengthMinutes = 240f;
    // Weather systems, the local weather textures and the full-screen weather pass (clouds, ground fog, haze).
    private WeatherField? _field;
    private WeatherMap _map = new(new Vector2(64, 64));
    private WeatherPass _pass = null!;
    private RtsCamera? _camera;
    private double _weatherTime, _mapBuiltAt = double.NaN, _mapRealClock;
    private float _weatherSpeed = 1f, _lowGround, _highGround = 8f;
    private double _stageDelay = 40;
    // Test overrides (--clouds, --weather-systems, --ground-fog = on|off): win over the options for this run.
    private bool? _cloudsOverride, _systemsOverride, _groundFogOverride;
    private bool GroundFogOn => _groundFogOverride ?? EnvironmentSettings.GroundFog;
    private Vector4 _fog;
    private Color _fogColor = Colors.Gray;
    private float _fogStrength;
    private bool _mapWasSystems;
    private int _seed;

    /// <summary>Current clock time in hours (0..24).</summary>
    public float Hour => _hour;
    public Climate Climate { get; private set; } = Climate.Summer;
    /// <summary>Weather at the camera this frame.</summary>
    public WeatherState Weather => _weather.State;
    /// <summary>Darkness that drives the unit lights (0 day .. 1 night), including heavy weather.</summary>
    public float LightsOn { get; private set; }
    /// <summary>The cycle's lighting this frame, before the weather and with the day factors in it (the QA's daylight measurements read it).</summary>
    public Daylight Light { get; private set; }
    /// <summary>Sun and ambient energy as applied this frame, weather included (the fill without the weight its flat colour gains, see Apply).</summary>
    public (float Sun, float Fill) AppliedEnergy =>
        (_sun.LightEnergy, _environment.AmbientLightEnergy * (1f - _environment.AmbientLightSkyContribution) / (1f - SkyContribution));
    /// <summary>The sky's share of the ambient light as applied this frame (the QA's daylight checks compare it with the cycle's).</summary>
    internal float AppliedSkyShare => _environment.AmbientLightSkyContribution;
    /// <summary>The haze's light colour as applied this frame, sRGB (the QA's daylight checks compare it with the cycle's).</summary>
    internal Color AppliedHazeLight => _environment.FogLightColor;
    /// <summary>The ambient light's energy as set on the environment this frame, with the weight its flat colour gains (the QA's daylight checks compare it with the cycle's).</summary>
    internal float AppliedAmbientEnergy => _environment.AmbientLightEnergy;
    /// <summary>The precipitation's brightness as applied this frame (the QA's daylight checks compare it with the cycle's).</summary>
    internal float AppliedPrecipitation => _weather.Brightness;

    public override void _EnterTree() => Instance = this;

    public override void _ExitTree()
    {
        if (Instance == this)
            Instance = null;
    }

    public override void _Ready()
    {
        ParseArgs();
        _hour = _args.TryGetValue("time", out var time) && ParseHour(time) is { } start ? start : EnvironmentSettings.StartHour;
        _frozen = _args.GetValueOrDefault("daynight", "on").Equals("off", StringComparison.OrdinalIgnoreCase);
        if (_args.TryGetValue("day-length", out var length) && float.TryParse(length, NumberStyles.Float, CultureInfo.InvariantCulture, out var minutes) && minutes > 0)
            _dayLengthOverride = Mathf.Min(minutes, MaxDayLengthMinutes); // bounded: the conversion to world ticks must not overflow
        _forcedWeather = _args.GetValueOrDefault("weather");
        // Debug: the weather clock runs this many times faster than the game (captures of passing systems).
        if (_args.TryGetValue("weather-speed", out var speed) && float.TryParse(speed, NumberStyles.Float, CultureInfo.InvariantCulture, out var factor) && factor > 0)
            _weatherSpeed = factor;
        if (_args.TryGetValue("weather-delay", out var delay) && double.TryParse(delay, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds))
            _stageDelay = Math.Max(seconds, 0);
        if (_args.TryGetValue("clouds", out var clouds))
            _cloudsOverride = clouds is not ("off" or "0" or "false");
        if (_args.TryGetValue("weather-systems", out var systems))
            _systemsOverride = systems is not ("off" or "0" or "false");
        if (_args.TryGetValue("ground-fog", out var groundFog))
            _groundFogOverride = groundFog is not ("off" or "0" or "false");

        _sky = new ProceduralSkyMaterial
        {
            SkyTopColor = new Color(0.32f, 0.45f, 0.62f),
            SkyHorizonColor = new Color(0.72f, 0.74f, 0.76f),
            GroundBottomColor = new Color(0.2f, 0.19f, 0.18f),
            GroundHorizonColor = new Color(0.62f, 0.6f, 0.58f),
            SunAngleMax = 20f,
        };

        _environment = new Godot.Environment
        {
            BackgroundMode = Godot.Environment.BGMode.Sky,
            Sky = new Sky { SkyMaterial = _sky, RadianceSize = Sky.RadianceSizeEnum.Size128 },
            AmbientLightSource = Godot.Environment.AmbientSource.Sky,
            AmbientLightSkyContribution = SkyContribution,
            AmbientLightEnergy = 0.7f,
            TonemapMode = Godot.Environment.ToneMapper.Aces,
            TonemapExposure = 1.1f,
            SsaoEnabled = true,
            SsaoRadius = 1.2f,
            SsaoIntensity = 1.6f,
            GlowEnabled = true,
            GlowIntensity = 0.4f,
            FogEnabled = true,
            FogLightColor = new Color(0.68f, 0.72f, 0.78f),
            FogDensity = 0.0012f,
            FogSkyAffect = 0.2f,
            AdjustmentEnabled = true,
        };
        AddChild(new WorldEnvironment { Name = "WorldEnvironment", Environment = _environment });

        // One shadowed light plays sun and moon (see DayCycle); lightning flashes use a second, shadowless one.
        _sun = new DirectionalLight3D
        {
            Name = "Sun",
            LightEnergy = 1.25f,
            LightColor = new Color(1f, 0.96f, 0.9f),
            ShadowEnabled = true,
            DirectionalShadowMode = DirectionalLight3D.ShadowMode.Parallel4Splits,
            DirectionalShadowMaxDistance = 220f,
        };
        AddChild(_sun);
        _flash = new DirectionalLight3D
        {
            Name = "LightningFlash",
            LightColor = new Color(0.8f, 0.86f, 1f),
            LightEnergy = 0f,
            ShadowEnabled = false,
            SkyMode = DirectionalLight3D.SkyModeEnum.LightOnly,
            Visible = false,
            Transform = new Transform3D(Basis.LookingAt(new Vector3(0.2f, -1f, 0.35f).Normalized(), Vector3.Forward), Vector3.Zero),
        };
        AddChild(_flash);

        _weather = new WeatherSystem { Name = "Weather", Hour = () => _hour, StageDelay = _stageDelay, SystemsOverride = _systemsOverride };
        AddChild(_weather);
        _pass = new WeatherPass { Name = "WeatherPass", Visible = false };
        AddChild(_pass);
        RenderingServer.GlobalShaderParameterSet(ShaderNames.GlobalCloudNoise, WeatherMap.CreateCloudNoise(2150));
        PublishMap();
        _lights = new UnitLights { Name = "UnitLights" };
        AddChild(_lights);

        Apply(0);
    }

    /// <summary>
    /// Connects the cycle to a running game: simulation clock, camera (weather follows it, lights are chosen around
    /// it) and the level's terrain (climate from its tile set; the random weather is seeded from the terrain, so it
    /// repeats per level).
    /// </summary>
    public void Attach(SimulationView view, RtsCamera camera, TerrainGrid terrain, Func<float, float, float> heightSampler)
    {
        _view = view;
        Climate = Climate.ForTileSet(terrain.TileSet);
        _gameClockClimate = Climate.OnGameClock();
        _weather.Camera = camera;
        _camera = camera;
        _weather.Climate = Climate;
        _weather.HeightSampler = heightSampler;
        _lastGameSeconds = GameSeconds();
        _weatherTime = _lastGameSeconds * _weatherSpeed;
        var heights = terrain.Heights;
        _seed = StableHash($"{terrain.CellsX}x{terrain.CellsY}/{terrain.TileSet}/{heights[heights.Length / 3]}/{heights[heights.Length / 2]}");
        var cells = new Vector2(terrain.CellsX, terrain.CellsY);
        _field = new WeatherField(Climate, cells, _seed);
        _weather.Field = _field;
        _map = new WeatherMap(cells);
        _mapBuiltAt = double.NaN;
        MeasureGround(cells, heightSampler);
        PublishMap();
        _weather.Begin(_seed, _weatherTime);
        if (_forcedWeather is { Length: > 0 } forced && !_weather.Force(forced))
            GD.PushWarning($"--weather={forced}: unknown (clear, rain, snow, storm, ash or random).");
        _lights.View = view;
        _lights.Camera = camera;
        GD.Print($"Environment: {Climate.Name} climate (tile set {terrain.TileSet}), {_hour:0.0} h, " +
                 $"{(Frozen ? "clock frozen" : $"day = {DayLengthMinutes:0.#} min")}" +
                 $"{(_forcedWeather is { Length: > 0 } ? $", weather {_forcedWeather}" : "")}.");
    }

    /// <summary>
    /// Whether the sky shows the simulation's clock: in every game (since 2026-12-02 solar power follows it in every game,
    /// SimWorld.SolarDaylight); the menus' scenes without a world keep the sky's own clock.
    /// </summary>
    public bool OnGameClock => _view?.World != null;

    /// <summary>
    /// The length of day the options ask for, in world ticks (SimWorld.DayLengthTicks, sent by World.DayClockSync in a
    /// single-player game; a network game takes the host's from its setup at the start instead): "Tageslänge"
    /// or <c>--day-length</c> (the original's exactly 16,384 ticks for "Original"); 0, the clock stopped, with
    /// "Tag-und-Nacht-Wechsel" off or <c>--daynight=off</c>.
    /// </summary>
    /// <remarks>The longest <c>--day-length</c> is <see cref="MaxDayLengthMinutes"/> (the simulation keeps a day within four hours anyway).</remarks>
    public int WantedDayLengthTicks
    {
        get
        {
            if (_frozen || !EnvironmentSettings.DayNightCycle)
                return 0;
            var minutes = _dayLengthOverride ?? Mathf.Max(EnvironmentSettings.DayLengthMinutes, 0.1f);
            return Mathf.RoundToInt(minutes * 60f * SimWorld.TicksPerSecond); // "Original" (13.65 min) rounds to 16,384
        }
    }

    /// <summary>The time of day <c>--time</c> asks for at the start, in ticks of the original's day after midnight; null without it.</summary>
    public int? WantedStartTimeOfDay =>
        _args.TryGetValue("time", out var time) && ParseHour(time) is { } hour ? Mathf.RoundToInt(hour / 24f * SimWorld.TicksPerDay) % SimWorld.TicksPerDay : null;

    /// <summary>The level's climate on the game's clock (<see cref="Climate.OnGameClock"/>), for <see cref="OnGameClock"/>.</summary>
    private Climate _gameClockClimate = Climate.Summer.OnGameClock();

    private bool Frozen => _view?.World is { } world ? world.DayLengthTicks == 0 : _frozen || !EnvironmentSettings.DayNightCycle;

    private float DayLengthMinutes => _view?.World is { DayLengthTicks: > 0 } world
        ? world.DayLengthTicks / (float)SimWorld.TicksPerSecond / 60f
        : _dayLengthOverride ?? Mathf.Max(EnvironmentSettings.DayLengthMinutes, 0.1f);

    /// <summary>
    /// The hour of the simulation's clock, interpolated within the current tick toward the clock tick the next world tick
    /// brings (a longer day's world ticks bring 0 or 1 clock tick), so the hour never steps back between ticks.
    /// </summary>
    private float GameClockHour(SimWorld world)
    {
        var within = (_view?.Alpha ?? 0f) * (double)(world.ClockTickAt(world.Tick + 1) - world.ClockTick);
        var tick = (world.ClockTick + SimWorld.SolarClockStartTick) % SimWorld.TicksPerDay + within;
        return (float)(tick * 24.0 / SimWorld.TicksPerDay) % 24f;
    }

    /// <summary>Whether the clock advances (cycle on and not frozen by <c>--daynight=off</c>); the HUD clock reads it.</summary>
    public bool ClockRunning => !Frozen;

    /// <summary>Real minutes of one game day at normal speed (option or <c>--day-length</c>).</summary>
    public float DayMinutes => DayLengthMinutes;

    /// <summary>Sets the clock (hours, 0..24).</summary>
    public void SetHour(float hour) => _hour = Mathf.PosMod(hour, 24f);

    /// <summary>
    /// A campaign's day goes on across its games (the home base between missions, the missions next to it): a game starts
    /// at the hour its last game left the base (<paramref name="hour"/>; null: the options' start hour stays). A frozen
    /// clock keeps its fixed hour, <c>--time</c> wins, and on the game's clock (<see cref="OnGameClock"/>) the simulation's
    /// clock gives the hour.
    /// </summary>
    public void ContinueDay(double? hour)
    {
        if (hour is not { } h || double.IsNaN(h) || Frozen || OnGameClock || _args.ContainsKey("time"))
            return;
        _hour = Mathf.PosMod((float)h, 24f);
        GD.Print($"Environment: the campaign's day goes on at {_hour:0.00} h.");
    }

    /// <summary>
    /// Weather and time requests of the mission script (<see cref="MissionRuntime.PresentationRequested"/>):
    /// <c>Rain</c>/<c>Snow</c>(x, y, range, upTime, constTime, downTime, intensity 1..10),
    /// <c>Storm</c>(x, y, range, up, const, down, rainIntensity, stormIntensity, stormPower),
    /// <c>Wind</c>(up, const, down, intensity, angle 0 north/64 east), and <c>Lighting</c>(x, y, power): a strike.
    /// Times are script ticks (20 per second). Returns true if handled.
    /// </summary>
    public bool OnMissionRequest(PresentationRequest request)
    {
        var a = request.Args;
        var now = GameSeconds();
        switch (request.Kind)
        {
            case "Rain" or "Snow" when a.Count >= 7:
                _weather.AddFront(new WeatherFront
                {
                    Precipitation = request.Kind == "Rain" ? Precipitation.Rain : Precipitation.Snow,
                    Intensity = Mathf.Clamp(a[6] / 10f, 0.05f, 1f),
                    Wind = request.Kind == "Rain" ? 1.5f : 1f,
                    WindAngle = Mathf.Pi * 0.75f,
                    Center = new Vector2(a[0] + 0.5f, a[1] + 0.5f),
                    Range = Math.Max(a[2], 1),
                    Start = now, Up = Seconds(a[3]), Hold = Seconds(a[4]), Down = Seconds(a[5]),
                    Scripted = true,
                });
                return true;
            case "Storm" when a.Count >= 9:
                _weather.AddFront(new WeatherFront
                {
                    Precipitation = Precipitation.Rain,
                    Intensity = Mathf.Clamp(a[6] / 10f, 0.05f, 1f),
                    Storm = Mathf.Clamp(a[7] / 10f, 0.05f, 1f),
                    StormPower = Mathf.Clamp(a[8] / 10f, 0.1f, 1f),
                    Wind = 2f + a[7] * 0.4f,
                    WindAngle = Mathf.Pi * 0.75f,
                    Center = new Vector2(a[0] + 0.5f, a[1] + 0.5f),
                    Range = Math.Max(a[2], 1),
                    Start = now, Up = Seconds(a[3]), Hold = Seconds(a[4]), Down = Seconds(a[5]),
                    Scripted = true,
                });
                return true;
            case "Wind" when a.Count >= 5:
                _weather.AddFront(new WeatherFront
                {
                    Wind = Mathf.Clamp(a[3], 1, 10) * 0.7f,
                    WindAngle = a[4] / 256f * Mathf.Tau,
                    Start = now, Up = Seconds(a[0]), Hold = Seconds(a[1]), Down = Seconds(a[2]),
                    Scripted = true,
                });
                return true;
            case "Lighting" when a.Count >= 3:
            {
                float x = a[0] + 0.5f, z = a[1] + 0.5f;
                var height = _view?.HeightSampler(x, z) ?? 0f;
                _weather.Strike(new Vector3(x, height, z), Mathf.Clamp(a[2] / 10f, 0.1f, 1f));
                return true;
            }
            case "SetTime" when a.Count >= 1 && !_args.ContainsKey("time") && !OnGameClock: // on the game's clock the simulation moved it
                // dayTick is 1/256 of a day: the engine sets the day tick to dayTick × 64 of its 16,384-tick day
                // (Earth2150.exe 0x469930), so SetTime(100), the campaign set-up value, is 09:22.
                SetHour(a[0] * 24f / 256f);
                GD.Print($"Mission request SetTime({a[0]}): clock set to {_hour:0.00} h.");
                return true;
            case "SetTime":
                return true;
            default:
                return false;
        }
    }

    private static double Seconds(int ticks) => Math.Max(ticks, 0) / (double)SimWorld.TicksPerSecond;

    /// <summary>Height range of the map's low ground (fog banks and ground fog fill it) from a coarse grid of samples.</summary>
    private void MeasureGround(Vector2 cells, Func<float, float, float> height)
    {
        var samples = new List<float>();
        for (var z = 0.5f; z < cells.Y; z += Mathf.Max(cells.Y / 24f, 1f))
        {
            for (var x = 0.5f; x < cells.X; x += Mathf.Max(cells.X / 24f, 1f))
                samples.Add(height(x, z));
        }

        samples.Sort();
        if (samples.Count == 0)
            return;
        float Percentile(float q) => samples[Mathf.Clamp((int)(q * (samples.Count - 1)), 0, samples.Count - 1)];
        _lowGround = Percentile(0.15f);
        _highGround = Mathf.Max(Percentile(0.6f), _lowGround + 3f);
        var top = Percentile(1f);
        RenderingServer.GlobalShaderParameterSet(ShaderNames.GlobalCloudLayer, new Vector4(top + 34f, 1f / 120f, 0f, 0f));
        _cloudBase = top + 34f;
    }

    private float _cloudBase = 60f;

    private void PublishMap()
    {
        RenderingServer.GlobalShaderParameterSet(ShaderNames.GlobalMap, _map.Texture);
        RenderingServer.GlobalShaderParameterSet(ShaderNames.GlobalMapRect, _map.Rect);
        _pass.Material.SetShaderParameter(ShaderNames.HazeMap, _map.HazeTexture);
    }

    /// <summary>Shader parameter names, created once (a string argument is converted to a new StringName on every call; these run every frame).</summary>
    private static class ShaderNames
    {
        public static readonly StringName AshColor = "ash_color";
        public static readonly StringName Atmo = "atmo";
        public static readonly StringName AtmoColor = "atmo_color";
        public static readonly StringName AtmoView = "atmo_view";
        public static readonly StringName BankColor = "bank_color";
        public static readonly StringName CloudDark = "cloud_dark";
        public static readonly StringName CloudLit = "cloud_lit";
        public static readonly StringName DustColor = "dust_color";
        public static readonly StringName ExploredTint = "explored_tint";
        public static readonly StringName Focus = "focus";
        public static readonly StringName GlobalCloudLayer = WeatherGlobals.CloudLayer;
        public static readonly StringName GlobalCloudNoise = WeatherGlobals.CloudNoise;
        public static readonly StringName GlobalCloudOffset = WeatherGlobals.CloudOffset;
        public static readonly StringName GlobalCloudSun = WeatherGlobals.CloudSun;
        public static readonly StringName GlobalDaylight = WeatherGlobals.Daylight;
        public static readonly StringName GlobalMap = WeatherGlobals.Map;
        public static readonly StringName GlobalMapRect = WeatherGlobals.MapRect;
        public static readonly StringName GlobalSkyColor = WeatherGlobals.SkyColor;
        public static readonly StringName HazeMap = "haze_map";
        public static readonly StringName LowGround = "low_ground";
        public static readonly StringName UnexploredTint = "unexplored_tint";
        public static readonly StringName WeatherRain = "weather_rain";
        public static readonly StringName WeatherSnowCover = "weather_snow_cover";
        public static readonly StringName WeatherWetness = "weather_wetness";
        public static readonly StringName WeatherWind = "weather_wind";
    }

    /// <summary>Simulation time in seconds, interpolated within the current tick (0 without a running game).</summary>
    private double GameSeconds() =>
        _view?.World is { } world ? (world.Tick + _view.Alpha) / (double)SimWorld.TicksPerSecond : 0d;

    public override void _Process(double delta)
    {
        var now = GameSeconds();
        var elapsed = Math.Max(now - _lastGameSeconds, 0);
        _lastGameSeconds = now;
        if (_view?.World is { } clockWorld)
            _hour = GameClockHour(clockWorld);
        else if (!Frozen && elapsed > 0)
            _hour = Mathf.PosMod(_hour + (float)(elapsed / (DayLengthMinutes * 60.0) * 24.0), 24f);

        _weatherTime += elapsed * _weatherSpeed;
        SyncSimWeather(); // the simulation's weather fronts and lightning (EnvironmentController.SimWeather.cs)
        _weather.Advance(_weatherTime, delta);
        Apply(elapsed * _weatherSpeed, delta);
        _lights.Update(LightsOn, _environment.TonemapExposure, delta);
    }

    /// <summary>Applies the clock and the weather to light, sky, ambient, fog and grading.</summary>
    private void Apply(double elapsedGameSeconds, double realDelta = 0)
    {
        var day = DayCycle.Sample(_hour, OnGameClock ? _gameClockClimate : Climate);
        Light = day;
        var weather = _weather.State;
        var overcast = weather.Overcast;
        day = DayCycle.UnderClouds(day, overcast); // every reader below shares the eased factors (#106)
        var storm = weather.Storm;
        var daylight = Mathf.SmoothStep(-8f, 12f, day.SunElevation);

        // Clouds swallow most direct light (sun and moon) and grey the sky; storms darken further.
        var dim = Mathf.Lerp(1f, 0.12f, overcast) * Mathf.Lerp(1f, 0.6f, storm);
        _sun.LightEnergy = day.LightEnergy * dim;
        _sun.LightColor = day.LightColor.Lerp(new Color(0.85f, 0.88f, 0.95f), overcast * 0.5f);
        _sun.GlobalTransform = new Transform3D(Basis.LookingAt(day.LightDirection, Vector3.Up), Vector3.Zero);

        var snowy = Mathf.Max(weather.Snow, weather.Ash * 0.4f) / Mathf.Max(weather.Precipitation, 1e-3f);
        var cloud = new Color(0.45f, 0.48f, 0.53f).Lerp(new Color(0.62f, 0.64f, 0.68f), snowy)
                    * Mathf.Lerp(0.06f, 1f, daylight) * Mathf.Lerp(1f, 0.55f, storm);
        if (weather.Ash > 0f)
            cloud = cloud.Lerp(new Color(0.36f, 0.3f, 0.27f) * Mathf.Lerp(0.08f, 1f, daylight), weather.Ash / Mathf.Max(weather.Precipitation, 1e-3f));
        var skyTop = day.SkyTop.Lerp(cloud * 0.85f, overcast * 0.9f);
        var horizon = day.SkyHorizon.Lerp(cloud, overcast * 0.9f);
        // Sky changes re-render the radiance map, so only push noticeable changes.
        if (Difference(skyTop, _appliedSkyTop) + Difference(horizon, _appliedHorizon) > 0.006f)
        {
            _appliedSkyTop = skyTop;
            _appliedHorizon = horizon;
            _sky.SkyTopColor = skyTop;
            _sky.SkyHorizonColor = horizon;
            _sky.GroundHorizonColor = day.GroundHorizon.Lerp(cloud * 0.08f, overcast * 0.7f);
            _sky.GroundBottomColor = day.GroundBottom;
        }

        var flash = weather.Flash;
        _environment.AmbientLightColor = day.AmbientColor.Lerp(new Color(0.74f, 0.8f, 0.9f), overcast * 0.7f) + new Color(0.7f, 0.76f, 1f) * flash * 0.5f;
        // Overcast daylight is diffuse: the sky takes over much of what the sun loses.
        // The energy scales the flat colour only, not the sky's share of the ambient light: the day's fill factor (#106) lowers
        // that share too and gives the flat colour the weight it gains by it, so the whole fill follows the factor and keeps its hue.
        var (skyShare, energyWeight) = DayCycle.AmbientSky(SkyContribution, day.FillFactor);
        _environment.AmbientLightSkyContribution = skyShare;
        _environment.AmbientLightEnergy = (day.AmbientEnergy * (1f + 0.75f * overcast * daylight) * Mathf.Lerp(1f, 0.7f, storm) + flash * 0.15f)
                                          * energyWeight;
        // The haze is lit by the same sky as the ground (the fog's light colour is sRGB, so the factor goes on in linear light).
        _environment.FogLightColor = DayCycle.Dim(day.FogColor.Lerp(cloud, overcast * 0.7f), day.FillFactor) + new Color(0.4f, 0.45f, 0.6f) * flash * 0.3f;
        // With ground fog on, the weather pass draws the weather's fog round the focus; the distance fog keeps a share.
        var weatherFog = GroundFogOn && _field != null ? 0.45f : 1f;
        _environment.FogDensity = day.FogDensity + (weather.Rain * 0.003f + weather.Snow * 0.0055f + weather.Ash * 0.0045f + storm * 0.0015f) * weatherFog;
        _environment.FogSunScatter = day.FogSunScatter * (1f - overcast);
        _environment.TonemapExposure = day.Exposure * (1f - 0.08f * overcast) * (1f - 0.15f * storm);
        _environment.AdjustmentSaturation = day.Saturation * (1f - 0.4f * overcast);
        _environment.GlowIntensity = Mathf.Lerp(0.4f, 0.6f, day.Night);

        // Moonlight casts softer shadows than the sun.
        _sun.ShadowOpacity = Mathf.Lerp(1f, 0.65f, day.Night);
        LiftFog(day.Night);

        _flash.Visible = flash > 0.01f;
        _flash.LightEnergy = flash * 0.75f;

        // Precipitation is unshaded: follow daylight with the day's fill factor (#106), but stay visible at night (lit by lamps and moon in reality).
        _weather.SetBrightness(DayCycle.PrecipitationBrightness(daylight, day.FillFactor, storm, flash));

        var gloom = Mathf.Clamp((overcast - 0.6f) * 1.2f + storm * 0.5f, 0f, 0.7f);
        LightsOn = Mathf.Max(day.Night, gloom);

        // Weather state for materials: wetness builds in rain within a minute and dries over a few; snow cover builds slowly.
        var dt = (float)elapsedGameSeconds;
        _wetness = Mathf.Clamp(_wetness + (weather.Rain > 0.05f ? weather.Rain * 0.03f : -0.006f) * dt, 0f, 1f);
        _snowCover = Mathf.Clamp(_snowCover + (weather.Snow > 0.05f ? weather.Snow * 0.006f : -0.002f) * dt, 0f, 1f);
        UpdateLocalWeather(day, weather, realDelta);
        RenderingServer.GlobalShaderParameterSet(ShaderNames.WeatherRain, weather.Rain);
        RenderingServer.GlobalShaderParameterSet(ShaderNames.WeatherWetness, _wetness);
        Core.GameAssets.SetWetness(_wetness);
        RenderingServer.GlobalShaderParameterSet(ShaderNames.WeatherSnowCover, _snowCover);
        RenderingServer.GlobalShaderParameterSet(ShaderNames.WeatherWind, weather.Wind);
        RenderingServer.GlobalShaderParameterSet(ShaderNames.GlobalDaylight, daylight * Mathf.Lerp(1f, 0.6f, overcast));
        var skyColor = _environment.FogLightColor;
        RenderingServer.GlobalShaderParameterSet(ShaderNames.GlobalSkyColor, new Vector3(skyColor.R, skyColor.G, skyColor.B));
    }

    /// <summary>
    /// Local weather: rebuilds the weather map (systems) or fills it with the focus values (one weather for the whole map),
    /// takes the ground wetness and snow at the focus from it, and drives the cloud globals and the weather pass.
    /// </summary>
    private void UpdateLocalWeather(Daylight day, WeatherState weather, double realDelta)
    {
        var focus3 = _camera?.GlobalPosition ?? Vector3.Zero;
        var focus = new Vector2(focus3.X, focus3.Z);
        var systems = _weather.UsesSystems && _field != null;
        _mapRealClock += realDelta;
        if (systems)
        {
            if (double.IsNaN(_mapBuiltAt) || !_mapWasSystems)
            {
                // Wetness and snow as if the last minutes had been simulated (loading a save, switching the option).
                for (var t = Math.Max(_weatherTime - 300, 0); t < _weatherTime; t += 15)
                {
                    _field!.Update(t, _hour);
                    _map.Rebuild(_field, 15, upload: false);
                }

                _field!.Update(_weatherTime, _hour);
                _map.Rebuild(_field, 0);
                _mapBuiltAt = _weatherTime;
                _mapRealClock = 0;
            }
            else if (_mapRealClock >= 0.15 && _weatherTime > _mapBuiltAt)
            {
                _map.Rebuild(_field!, _weatherTime - _mapBuiltAt);
                _mapBuiltAt = _weatherTime;
                _mapRealClock = 0;
            }

            (_wetness, _snowCover) = _map.GroundAt(focus);
        }
        else if (_mapRealClock >= 0.25 || _mapWasSystems || double.IsNaN(_mapBuiltAt))
        {
            _map.Fill(_wetness, _snowCover, weather.Precipitation, Mathf.Max(weather.Overcast, _field?.BaseCloud ?? 0.2f));
            _mapBuiltAt = _weatherTime;
            _mapRealClock = 0;
        }

        _mapWasSystems = systems;

        // Clouds: shadows need direct light; a closed deck (overcast at the focus) leaves no pattern to see.
        var camera = _camera?.Camera;
        var cameraHeight = camera?.GlobalPosition.Y ?? 0f;
        var cameraDistance = camera != null && _camera != null ? camera.GlobalPosition.DistanceTo(_camera.GlobalPosition) : 40f;
        var direct = DayCycle.CloudSunlight(day);
        var clouds = (_cloudsOverride ?? EnvironmentSettings.Clouds) && _field != null;
        var shadow = clouds ? 0.5f * direct * (1f - 0.7f * weather.Overcast) : 0f;
        // Visible clouds only from high up (zoomed far out), fading in so they never sit in a close view.
        var visible = clouds ? Mathf.SmoothStep(_cloudBase + 50f, _cloudBase + 170f, cameraHeight) * 0.55f : 0f;
        RenderingServer.GlobalShaderParameterSet(ShaderNames.GlobalCloudLayer, new Vector4(_cloudBase, 1f / 120f, shadow, visible));
        RenderingServer.GlobalShaderParameterSet(ShaderNames.GlobalCloudOffset, _field?.CloudOffset(_weatherTime) ?? Vector2.Zero);
        RenderingServer.GlobalShaderParameterSet(ShaderNames.GlobalCloudSun, -day.LightDirection.Normalized());

        // Ground fog as in the original (see GroundFog): coefficients by clock and weather, eased so changes never pop.
        var fog = GroundFog(day, weather);
        var blend = 1f - Mathf.Exp(-(float)realDelta * 1.5f);
        if (_fog == Vector4.Zero)
            blend = 1f; // the first frame starts at the target
        _fog = _fog.Lerp(fog.Coefficients, blend);
        _fogColor = _fogColor.Lerp(fog.Color, blend);
        _fogStrength = Mathf.Lerp(_fogStrength, fog.Strength, blend);
        var light = DayCycle.WeatherLight(day, weather.Overcast, weather.Flash);
        var material = _pass.Material;
        material.SetShaderParameter(ShaderNames.Focus, focus3);
        material.SetShaderParameter(ShaderNames.Atmo, _fog);
        // Distances shrink when zoomed out beyond the original's view, so the fog keeps its share of the screen.
        material.SetShaderParameter(ShaderNames.AtmoView, new Vector4(FogNearCells, Mathf.Min(1f, FogViewCells / Mathf.Max(cameraDistance, 1f)), 0.9f, _fogStrength));
        material.SetShaderParameter(ShaderNames.AtmoColor, ToVector(_fogColor * light * 0.7f + day.AmbientColor * 0.02f));
        material.SetShaderParameter(ShaderNames.LowGround, new Vector2(_lowGround + 0.5f, _highGround + 2f));
        material.SetShaderParameter(ShaderNames.BankColor, ToVector(new Color(0.8f, 0.82f, 0.86f) * light * 0.66f));
        material.SetShaderParameter(ShaderNames.DustColor, ToVector(new Color(0.72f, 0.55f, 0.36f) * light * 0.6f));
        material.SetShaderParameter(ShaderNames.AshColor, ToVector(new Color(0.32f, 0.29f, 0.27f) * light * 0.6f));
        var cloudLight = light * (1f + weather.Flash);
        material.SetShaderParameter(ShaderNames.CloudLit, ToVector(new Color(0.95f, 0.95f, 0.97f) * cloudLight * 0.8f));
        material.SetShaderParameter(ShaderNames.CloudDark, ToVector(new Color(0.55f, 0.58f, 0.64f) * cloudLight * 0.5f * (1f - 0.4f * weather.Storm)));
        _pass.SetActive(_field != null && (shadow > 0.001f || visible > 0.001f || _fog.X > 0.001f || systems));
    }

    private static Vector3 ToVector(Color c) => new(c.R, c.G, c.B);

    /// <summary>Distance (cells) the original's camera stood from what it looked at; fog distances start there.</summary>
    private const float FogNearCells = 8f;
    /// <summary>Camera distance up to which fog distances are true distances; further out they are scaled down.</summary>
    private const float FogViewCells = 32f;
    /// <summary>Share of the original's fog curve drawn for the clock alone (a light atmospheric haze).</summary>
    private const float HazeStrength = 0.35f;
    /// <summary>Share drawn in thick weather (snow, fog banks, dust storms, heavy rain).</summary>
    private const float WeatherFogStrength = 0.6f;

    /// <summary>
    /// The original's terrain fog (Earth2150.exe, console variables <c>Graph.Fog.Color0..5</c>, <c>A0..5</c>, <c>B0..5</c>,
    /// <c>C0..5</c>; defaults set in code, no lighting files ship): six keys at 0, 4, 8, 12, 16 and 20 o'clock, linearly
    /// interpolated, and per vertex <c>fog = clamp(A·d^B + C, 0, 255)</c> with d the distance from the camera in cells
    /// (255 = hidden). Dense grey mist at 08:00, clear to 25 cells at noon, a warm haze at 20:00, black at night.
    /// Here d starts a few cells out from the focus (<see cref="FogNearCells"/>), so the area round it stays playable,
    /// and weather at the focus (snow, rain, fog banks, dust) pulls the coefficients towards a dense set of its own.
    /// Returns (A, B, C, hill rise) and the colour (linear).
    /// </summary>
    private (Vector4 Coefficients, Color Color, float Strength) GroundFog(Daylight day, WeatherState weather)
    {
        if (!GroundFogOn || _field == null)
            return (new Vector4(0f, 1f, -255f, 0.35f), _fogColor, 0f);
        // Keys 0..5 (hour 4·i): colour (sRGB as the original), A, B, C.
        ReadOnlySpan<(float R, float G, float B, float A, float Bexp, float C)> keys =
        [
            (0f, 0f, 0f, 2f, 1f, 0f),
            (0f, 0f, 0f, 2f, 1f, 0f),
            (0.5f, 0.5f, 0.5f, 4f, 1.3f, 0f),
            (0.7f, 0.7f, 0.7f, 4f, 1f, -100f),
            (0.7f, 0.7f, 0.7f, 4f, 1f, -100f),
            (0.6f, 0.4f, 0.3f, 2f, 1f, 0f),
        ];
        var position = Mathf.PosMod(_hour, 24f) / 4f;
        var i = (int)position % 6;
        var t = position - Mathf.Floor(position);
        var k0 = keys[i];
        var k1 = keys[(i + 1) % 6];
        var coefficients = new Vector4(Mathf.Lerp(k0.A, k1.A, t), Mathf.Lerp(k0.Bexp, k1.Bexp, t), Mathf.Lerp(k0.C, k1.C, t), 0.35f);
        var color = new Color(Mathf.Lerp(k0.R, k1.R, t), Mathf.Lerp(k0.G, k1.G, t), Mathf.Lerp(k0.B, k1.B, t)).SrgbToLinear();
        // The original fogs into black at night; ours keeps a moonlit floor so distant land stays readable.
        color = color.Lerp(day.FogColor * 0.5f, 0.35f) + new Color(0.03f, 0.035f, 0.05f) * day.Night;
        coefficients.X *= Mathf.Lerp(1f, 0.75f, day.Night);

        // The clock's fog is only a light haze here (the dense mist in the original's pictures is its fog of war);
        // weather fog gets stronger.
        var strength = HazeStrength;
        // Weather at the focus: snow and fog banks close in like the 08:00 mist, rain and dust a little less.
        void Toward(float amount, Vector4 target, Color tint)
        {
            amount = Mathf.Clamp(amount, 0f, 1f);
            if (amount <= 0.001f)
                return;
            coefficients = new Vector4(Mathf.Lerp(coefficients.X, target.X, amount), Mathf.Lerp(coefficients.Y, target.Y, amount),
                Mathf.Lerp(coefficients.Z, target.Z, amount), Mathf.Lerp(coefficients.W, target.W, amount));
            color = color.Lerp(tint, amount);
            strength = Mathf.Max(strength, Mathf.Lerp(HazeStrength, WeatherFogStrength, amount));
        }

        var grey = day.FogColor.Lerp(new Color(0.62f, 0.64f, 0.68f), 0.6f);
        Toward(weather.Snow * 1.1f, new Vector4(3.5f, 1.3f, -15f, 0.25f), new Color(0.78f, 0.8f, 0.84f));
        Toward(weather.Rain * 0.8f, new Vector4(3f, 1.15f, -10f, 0.3f), grey);
        Toward(weather.Fog * 1.1f, new Vector4(4f, 1.3f, -10f, 0.6f), new Color(0.74f, 0.76f, 0.8f));
        Toward(weather.Dust * 1.1f, new Vector4(4f, 1.25f, 0f, 0.2f), new Color(0.7f, 0.55f, 0.38f));
        return (coefficients, color, strength);
    }

    /// <summary>
    /// Fog of war multiplies the picture; at night that would leave explored and unexplored land almost black, so its
    /// tints are lifted with the darkness (the fog shader's own defaults stay the daytime look).
    /// </summary>
    private void LiftFog(float night)
    {
        if (_view?.Fog?.GetNodeOrNull<MeshInstance3D>("FogPass")?.MaterialOverride is not ShaderMaterial fog)
            return;
        if (_fogTints == null)
        {
            var shader = fog.Shader.GetRid();
            _fogTints = (RenderingServer.ShaderGetParameterDefault(shader, "explored_tint").AsVector3(),
                RenderingServer.ShaderGetParameterDefault(shader, "unexplored_tint").AsVector3());
        }

        var lift = 1f + 0.9f * night;
        if (Mathf.IsEqualApprox(lift, _fogLift))
            return;
        _fogLift = lift;
        fog.SetShaderParameter(ShaderNames.ExploredTint, (_fogTints.Value.Explored * lift).Clamp(Vector3.Zero, Vector3.One));
        fog.SetShaderParameter(ShaderNames.UnexploredTint, (_fogTints.Value.Unexplored * lift).Clamp(Vector3.Zero, Vector3.One));
    }

    private static float Difference(Color a, Color b) => Mathf.Abs(a.R - b.R) + Mathf.Abs(a.G - b.G) + Mathf.Abs(a.B - b.B);

    /// <summary>"14", "14:30" or "14.5" → hours.</summary>
    private static float? ParseHour(string text)
    {
        var parts = text.Split(':');
        if (!float.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var hours))
            return null;
        if (parts.Length > 1 && float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var minutes))
            hours += minutes / 60f;
        return Mathf.PosMod(hours, 24f);
    }

    private static int StableHash(string text)
    {
        var hash = 2166136261u;
        foreach (var c in text)
            hash = (hash ^ c) * 16777619u;
        return (int)(hash & 0x7FFFFFFF);
    }

    private void ParseArgs()
    {
        foreach (var arg in OS.GetCmdlineUserArgs())
        {
            var trimmed = arg.TrimStart('-');
            var eq = trimmed.IndexOf('=');
            if (eq < 0)
                _args[trimmed] = "";
            else
                _args[trimmed[..eq]] = trimmed[(eq + 1)..];
        }
    }
}
