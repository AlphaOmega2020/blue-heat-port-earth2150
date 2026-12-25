using Earth2150.Audio;
using Earth2150.Camera;
using Earth2150.World;
using Godot;

namespace Earth2150.Atmosphere;

/// <summary>
/// Rain, snow, ash, thunderstorms and wind. Fronts come from the mission script (<see cref="AddFront"/>) or, unless
/// a script took over, from the level's <see cref="Climate"/>. Presents them with GPU particles in a box in front of the
/// camera (scaled with zoom, so streaks and flakes look alike from close-ups to map views), lightning bolts and flashes,
/// the original thunder sounds (<c>SND_THUNDER</c>) and the unused <c>special\rain.wav</c> / <c>special\wind.wav</c>
/// loops. Driven by <see cref="EnvironmentController"/> with game time, so pause and game speed apply.
/// Presentation only: randomness uses <see cref="System.Random"/>, never the simulation's. Underground
/// (<see cref="LayerView.IsUnderground"/>) precipitation and weather sounds stop; the fronts keep running.
/// </summary>
public partial class WeatherSystem : Node3D
{
    // The world-space column is wider than the view (so pans stay covered), hence the generous counts.
    private const int RainAmount = 32000;
    private const int FlakeAmount = 32000;
    // Precipitation falls in world space through a column of air over the camera's focus (cells per second at the
    // closest zoom; both speed up a little when zoomed out so the motion stays readable). Lifetimes are fixed; the
    // column height is speed × lifetime, so every particle falls from the top of the column to the ground.
    private const float RainFallSpeed = 16f;
    private const float FlakeFallSpeed = 2.6f;
    private const float RainLifetime = 1.8f;
    private const float FlakeLifetime = 6f;

    /// <summary>Culling bounds around the emitter (the widest column plus particles left behind by a quick pan).</summary>
    private static readonly Aabb WorldColumnBounds = new(new Vector3(-220, -40, -220), new Vector3(440, 160, 440));

    private readonly List<WeatherFront> _fronts = [];
    private readonly List<(double RealTime, float Power)> _flashes = [];
    private readonly List<(double DueRealTime, float Volume)> _thunder = [];
    private readonly List<(MeshInstance3D Bolt, double Born)> _bolts = [];
    private Random _random = new();
    private Node3D _anchor = null!;
    private GpuParticles3D _rain = null!, _flakes = null!;
    private ParticleProcessMaterial _rainProcess = null!, _flakeProcess = null!;
    private ShaderMaterial _rainMaterial = null!, _flakeMaterial = null!, _boltMaterial = null!;
    private OmniLight3D _strikeLight = null!;
    private AudioStreamPlayer? _rainLoop, _windLoop;
    private readonly AudioStreamPlayer[] _thunderPlayers = new AudioStreamPlayer[3];
    private double _realTime, _gameTime, _nextClimateFront, _nextStrike = double.MaxValue;
    private Vector2 _breeze;
    private Color _flakeTint = SnowTint;
    private bool _scriptedWeather;
    private string? _stage;
    private int _strikes;
    private static readonly Color SnowTint = new(0.95f, 0.97f, 1f);
    private static readonly Color AshTint = new(0.6f, 0.56f, 0.53f);
    private static readonly Color DustTint = new(0.78f, 0.62f, 0.42f);

    public RtsCamera? Camera { get; set; }
    /// <summary>Moving weather systems (option "Neues Wetter"); null or the option off: one weather for the whole map.</summary>
    public WeatherField? Field { get; set; }
    /// <summary>Clock time (hours) for fog banks around dawn.</summary>
    public Func<float> Hour { get; set; } = () => 12f;
    /// <summary>Weather seconds until a staged test system reaches the focus (<c>--weather-delay=S</c>).</summary>
    public double StageDelay { get; set; } = 40;
    /// <summary>Whether <see cref="Field"/> drives the weather this frame.</summary>
    public bool UsesSystems => Field != null && (SystemsOverride ?? EnvironmentSettings.WeatherSystems);
    /// <summary>Test override of the "Neues Wetter" option (<c>--weather-systems=on|off</c>).</summary>
    public bool? SystemsOverride { get; set; }
    public Climate Climate { get; set; } = Climate.Summer;
    /// <summary>Ground height at Godot X/Z (strike positions); flat without a level.</summary>
    public Func<float, float, float> HeightSampler { get; set; } = (_, _) => 0f;
    /// <summary>The weather at the camera after the last <see cref="Advance"/>.</summary>
    public WeatherState State { get; private set; }
    /// <summary>Forced weather for tests (--weather=...): no climate fronts, a permanent front of this kind if any.</summary>
    public bool Forced { get; private set; }

    public override void _Ready()
    {
        _anchor = new Node3D { Name = "Precipitation" };
        AddChild(_anchor);
        (_rain, _rainProcess, _rainMaterial) = CreateRain();
        (_flakes, _flakeProcess, _flakeMaterial) = CreateFlakes();
        _anchor.AddChild(_rain);
        _anchor.AddChild(_flakes);

        _boltMaterial = WeatherShaders.Material(WeatherShaders.Bolt);
        _strikeLight = new OmniLight3D { Name = "StrikeLight", OmniRange = 45f, LightEnergy = 0f, ShadowEnabled = false, Visible = false,
            LightColor = new Color(0.78f, 0.84f, 1f), OmniAttenuation = 1.4f, LightCullMask = ~LayerView.UndergroundRenderLayer };
        AddChild(_strikeLight);

        for (var i = 0; i < _thunderPlayers.Length; i++)
        {
            _thunderPlayers[i] = new AudioStreamPlayer { Name = $"Thunder{i}", Bus = AudioBuses.Effects };
            AddChild(_thunderPlayers[i]);
        }
    }

    /// <summary>Seeds the presentation randomness (per level, so a level's weather repeats) and schedules the first front.</summary>
    public void Begin(int seed, double gameTime)
    {
        _random = new Random(seed);
        _gameTime = gameTime;
        var breezeAngle = (float)(_random.NextDouble() * Mathf.Tau);
        _breeze = new Vector2(Mathf.Sin(breezeAngle), -Mathf.Cos(breezeAngle)) * 0.6f;
        // The first front waits a few minutes so games start under a clear sky.
        _nextClimateFront = gameTime + Lerp(150, 330);
    }

    /// <summary>
    /// Forces the weather for the rest of the run: "clear", "rain", "snow", "storm", "ash", or "random" (the climate's
    /// next front right away). Returns false for an unknown kind.
    /// </summary>
    public bool Force(string kind)
    {
        if (Field != null && kind.ToLowerInvariant() is "front" or "thunder" or "cell" or "squall" or "dust" or "plume" or "fog")
        {
            // Staged on the first frame, once the camera has its starting focus.
            _stage = kind.ToLowerInvariant();
            Forced = true;
            return true;
        }

        var permanent = 1e9;
        WeatherFront? front = kind.ToLowerInvariant() switch
        {
            "clear" or "off" or "none" => null,
            "rain" => new WeatherFront { Precipitation = Precipitation.Rain, Intensity = 0.75f, Wind = 2f, Hold = permanent, Start = _gameTime },
            "snow" => new WeatherFront { Precipitation = Precipitation.Snow, Intensity = 0.8f, Wind = 1.2f, Hold = permanent, Start = _gameTime },
            "ash" => new WeatherFront { Precipitation = Precipitation.Ash, Intensity = 0.7f, Wind = 0.8f, Hold = permanent, Start = _gameTime },
            "storm" => new WeatherFront { Precipitation = Precipitation.Rain, Intensity = 1f, Storm = 0.8f, StormPower = 0.8f, Wind = 5f,
                Hold = permanent, Start = _gameTime },
            "random" => ClimateFront(_gameTime, immediate: true),
            _ => null,
        };
        if (front == null && kind.ToLowerInvariant() is not ("clear" or "off" or "none"))
            return false;

        Forced = !kind.Equals("random", StringComparison.OrdinalIgnoreCase);
        _fronts.Clear();
        if (front != null)
        {
            front = front is { Wind: > 0 } ? WithAngle(front) : front;
            _fronts.Add(front);
            AddSystem(front, mapWide: !kind.Equals("random", StringComparison.OrdinalIgnoreCase));
        }
        if (front?.Storm > 0)
            _nextStrike = _gameTime + 1.5;
        return true;
    }

    private WeatherFront WithAngle(WeatherFront front) => new()
    {
        Precipitation = front.Precipitation, Intensity = front.Intensity, Storm = front.Storm, StormPower = front.StormPower,
        Wind = front.Wind, WindAngle = Mathf.Atan2(_breeze.X, -_breeze.Y), Center = front.Center, Range = front.Range,
        Start = front.Start, Up = front.Up, Hold = front.Hold, Down = front.Down, Scripted = front.Scripted,
    };

    /// <summary>
    /// Test weather systems (<c>--weather=front|thunder|squall|dust|plume|fog</c>): one system of that kind that reaches
    /// the camera's starting focus <see cref="StageDelay"/> weather seconds after the start, then passes on.
    /// </summary>
    private bool Stage(string kind)
    {
        var field = Field!;
        var map = field.MapSize;
        var size = Mathf.Max(map.X, map.Y);
        var wind = field.WindAt(_gameTime);
        var heading = wind.Normalized();
        var side = new Vector2(-heading.Y, heading.X);
        var focus3 = Camera?.GlobalPosition ?? new Vector3(map.X / 2, 0, map.Y / 2);
        var focus = new Vector2(focus3.X, focus3.Z);
        WeatherCell cell;
        switch (kind)
        {
            case "front":
                cell = new WeatherCell { Kind = WeatherKind.RainFront, Axis = side, Length = size * 0.6f, Width = 20f, Bend = 0.5f, Intensity = 0.85f,
                    Precipitation = Climate.Weather == Precipitation.Snow ? Precipitation.Snow : Precipitation.Rain, Velocity = wind * 1.2f };
                break;
            case "thunder" or "cell":
                cell = new WeatherCell { Kind = WeatherKind.Thunderstorm, Axis = heading, Length = 22f, Width = 18f, Intensity = 1f, Storm = 0.9f,
                    StormPower = 0.9f, Precipitation = Precipitation.Rain, Velocity = wind * 1.2f };
                break;
            case "squall":
                cell = new WeatherCell { Kind = WeatherKind.SnowSquall, Axis = heading, Length = 32f, Width = 20f, Intensity = 0.9f,
                    Precipitation = Precipitation.Snow, Velocity = wind * 1.5f };
                break;
            case "dust":
                cell = new WeatherCell { Kind = WeatherKind.DustStorm, Axis = side, Length = size * 0.5f, Width = 30f, Bend = 0.3f, Intensity = 0.9f,
                    Velocity = wind * 1.6f };
                break;
            case "plume":
                cell = new WeatherCell { Kind = WeatherKind.AshPlume, Axis = heading, Length = size * 0.5f, Width = 30f, Intensity = 0.85f,
                    Precipitation = Precipitation.Ash, Center = focus - heading * size * 0.15f };
                break;
            case "fog":
                field.AlwaysFog = true;
                cell = new WeatherCell { Kind = WeatherKind.FogBank, Axis = side, Length = size * 0.4f, Width = size * 0.25f, Intensity = 0.9f,
                    Center = focus, Velocity = wind * 0.15f };
                break;
            default:
                return false;
        }

        if (kind != "plume" && kind != "fog")
            cell.Center = focus - cell.Velocity * (float)StageDelay;
        cell.Seed = kind.Length;
        field.Extra.Add((new WeatherFront { Start = _gameTime, Up = Math.Clamp(StageDelay * 0.5, 1, 20), Hold = 1e9, Down = 20 }, cell));
        if (cell.Storm > 0)
            _nextStrike = _gameTime + 1.5;
        return true;
    }

    /// <summary>A front as a weather system: where the script put it (or the whole map), standing still.</summary>
    private void AddSystem(WeatherFront front, bool mapWide = false)
    {
        if (Field == null || (front.Precipitation == Precipitation.None && front.Storm <= 0f))
            return;
        var map = Field.MapSize;
        var range = front.Center == null || mapWide ? Mathf.Max(map.X, map.Y) * 3f : front.Range + 12f;
        Field.Extra.Add((front, new WeatherCell
        {
            Kind = WeatherKind.Scripted, Precipitation = front.Precipitation, Center = front.Center ?? map / 2, Axis = Vector2.Right,
            Length = range, Width = range, Intensity = front.Intensity, Storm = front.Storm, StormPower = front.StormPower,
        }));
    }

    /// <summary>Adds a front (mission scripts). Scripted fronts stop the random climate weather for the rest of the game.</summary>
    public void AddFront(WeatherFront front)
    {
        if (front.Scripted)
            _scriptedWeather = true;
        _fronts.Add(front);
        AddSystem(front);
        if (front.Storm > 0 && _nextStrike > _gameTime + 3)
            _nextStrike = _gameTime + 1 + _random.NextDouble() * 2;
    }

    /// <summary>Takes a front away again (the simulation's weather ended, was cleared or moved; EnvironmentController.SimWeather).</summary>
    public void RemoveFront(WeatherFront front)
    {
        _fronts.Remove(front);
        Field?.Extra.RemoveAll(e => ReferenceEquals(e.Front, front));
    }

    /// <summary>A lightning strike at a Godot position with power 0..1 (script <c>Lighting</c>, storms).</summary>
    public void Strike(Vector3 at, float power, bool bolt = true)
    {
        power = Mathf.Clamp(power, 0.1f, 1f);
        _flashes.Add((_realTime, power));
        if (bolt)
            SpawnBolt(at, power);

        var focus = Camera?.GlobalPosition ?? at;
        var distance = new Vector2(at.X - focus.X, at.Z - focus.Z).Length();
        var volume = power * Mathf.Clamp(1.2f - distance / 140f, 0.25f, 1f);
        _thunder.Add((_realTime + 0.25 + distance / 70.0 + _random.NextDouble() * 0.3, volume));
    }

    /// <summary>Advances the weather to game time <paramref name="gameTime"/> (seconds) and updates every visual.</summary>
    public void Advance(double gameTime, double delta)
    {
        _realTime += delta;
        _gameTime = gameTime;
        if (_stage != null && Field != null)
        {
            Stage(_stage);
            _stage = null;
        }

        _fronts.RemoveAll(f => f.End < gameTime);
        ScheduleClimate(gameTime);

        var focus3 = Camera?.GlobalPosition ?? Vector3.Zero;
        var focus = new Vector2(focus3.X, focus3.Z);
        var state = new WeatherState { Wind = _breeze };
        var systems = UsesSystems;
        if (systems)
            state = ViewWeather(gameTime, focus);
        foreach (var front in _fronts)
        {
            // With weather systems, fronts only add their wind here (their rain, snow and storms are systems).
            if (systems && (front.Precipitation != Precipitation.None || front.Storm > 0f))
                continue;
            var amount = front.Envelope(gameTime) * front.Coverage(focus);
            if (amount <= 0f)
                continue;
            var precipitation = front.Intensity * amount;
            switch (front.Precipitation)
            {
                case Precipitation.Rain: state.Rain = Mathf.Max(state.Rain, precipitation); break;
                case Precipitation.Snow: state.Snow = Mathf.Max(state.Snow, precipitation); break;
                case Precipitation.Ash: state.Ash = Mathf.Max(state.Ash, precipitation); break;
            }

            state.Storm = Mathf.Max(state.Storm, front.Storm * amount);
            if (front.Precipitation != Precipitation.None || front.Storm > 0f)
                state.Overcast = Mathf.Max(state.Overcast, amount * Mathf.Lerp(0.55f, 1f, Mathf.Max(front.Intensity, front.Storm)));
            state.Wind += front.WindVector * amount;
        }

        // Storm gusts.
        if (state.Storm > 0f)
            state.Wind *= 1f + 0.35f * Mathf.Sin((float)gameTime * 0.7f) * Mathf.Sin((float)gameTime * 1.9f + 1f) * state.Storm;

        UpdateLightning(gameTime, delta, focus3, state.Storm);
        state.Flash = FlashBrightness();
        State = state;

        UpdateParticles(state);
        UpdateAudio(state, delta);
    }

    /// <summary>
    /// The weather the camera sees: the systems sampled at the focus and round it (the circle widens when zoomed out).
    /// </summary>
    private WeatherState ViewWeather(double gameTime, Vector2 focus)
    {
        var field = Field!;
        field.Random = !Forced && !_scriptedWeather && EnvironmentSettings.RandomWeather;
        field.Update(gameTime, Hour());
        var wind = field.WindAt(gameTime);
        var camera = Camera?.Camera;
        var radius = Mathf.Clamp((camera != null ? camera.GlobalPosition.DistanceTo(Camera!.GlobalPosition) : 40f) * 0.4f, 4f, 90f);
        var sum = new WeatherSample();
        var total = 0f;
        for (var i = 0; i < 5; i++)
        {
            var at = i == 0 ? focus : focus + new Vector2(Mathf.Cos(i * Mathf.Pi / 2), Mathf.Sin(i * Mathf.Pi / 2)) * radius;
            var w = i == 0 ? 2f : 0.5f;
            var s = field.Sample(at, wind);
            sum.Rain += s.Rain * w; sum.Snow += s.Snow * w; sum.Ash += s.Ash * w; sum.Dust += s.Dust * w; sum.Fog += s.Fog * w;
            sum.Storm += s.Storm * w; sum.Cloud += s.Cloud * w; sum.Wind += s.Wind * w;
            total += w;
        }

        var cloud = sum.Cloud / total;
        var dust = sum.Dust / total;
        return new WeatherState
        {
            Rain = sum.Rain / total, Snow = sum.Snow / total, Ash = sum.Ash / total, Storm = sum.Storm / total, Dust = dust, Fog = sum.Fog / total,
            Overcast = Mathf.Max(Mathf.SmoothStep(field.BaseCloud + 0.05f, 0.95f, cloud), dust * 0.5f),
            Wind = sum.Wind / total,
        };
    }

    /// <summary>Where lightning strikes: inside the stormiest system near the view, or null (round the focus).</summary>
    private Vector3? StrikeSite(Vector2 focus, float spread)
    {
        if (!UsesSystems)
            return null;
        WeatherCell? best = null;
        var bestScore = 0f;
        foreach (var cell in Field!.Cells)
        {
            var score = cell.Storm * cell.Strength / (1f + cell.Center.DistanceTo(focus) / (spread * 2f));
            if (score > bestScore)
            {
                bestScore = score;
                best = cell;
            }
        }

        if (best is not { } storm)
            return null;
        var angle = (float)(_random.NextDouble() * Mathf.Tau);
        var r = (float)Math.Sqrt(_random.NextDouble()) * Mathf.Min(storm.Length, storm.Width) * 0.6f;
        if (storm.Kind == WeatherKind.Scripted)
            r = (float)Math.Sqrt(_random.NextDouble()) * spread;
        var center = storm.Kind == WeatherKind.Scripted ? focus : storm.Center;
        var at = center + new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * r;
        return new Vector3(at.X, HeightSampler(at.X, at.Y), at.Y);
    }

    private void ScheduleClimate(double gameTime)
    {
        if (UsesSystems || Forced || _scriptedWeather || !EnvironmentSettings.RandomWeather || Climate.Weather == Precipitation.None)
            return;
        if (gameTime < _nextClimateFront || _fronts.Any(f => !f.Scripted && f.End > gameTime))
            return;

        var front = ClimateFront(gameTime, immediate: false);
        _fronts.Add(front);
        if (front.Storm > 0)
            _nextStrike = front.Start + front.Up * 0.6;
        // Gap after this front so the share of weather time matches the climate.
        var share = Mathf.Clamp(Climate.WeatherShare, 0.05f, 0.9f);
        var duration = front.End - front.Start;
        _nextClimateFront = front.End + duration * (1 - share) / share * Lerp(0.6, 1.4);
    }

    private WeatherFront ClimateFront(double gameTime, bool immediate)
    {
        var storm = Climate.Weather == Precipitation.Rain && _random.NextDouble() < Climate.StormChance;
        var intensity = (float)Lerp(0.45, 1.0);
        var wind = (float)(storm ? Lerp(3.5, 6) : Lerp(0.5, 2.5));
        var angle = (float)(_random.NextDouble() * Mathf.Tau);
        return new WeatherFront
        {
            Precipitation = Climate.Weather == Precipitation.None ? Precipitation.Rain : Climate.Weather,
            Intensity = storm ? Mathf.Max(intensity, 0.8f) : intensity,
            Storm = storm ? (float)Lerp(0.5, 1) : 0f,
            StormPower = storm ? (float)Lerp(0.5, 1) : 0f,
            Wind = wind,
            WindAngle = angle,
            Start = gameTime,
            Up = immediate ? 1 : Lerp(35, 70),
            Hold = Lerp(110, 260),
            Down = Lerp(35, 70),
        };
    }

    private double Lerp(double a, double b) => a + (b - a) * _random.NextDouble();

    // ---- lightning

    private void UpdateLightning(double gameTime, double delta, Vector3 focus, float storm)
    {
        if (storm > 0.05f && gameTime >= _nextStrike)
        {
            // Strikes mostly in and around the view (ahead of the camera); some are sheet lightning inside the
            // clouds (flash only, weaker).
            var camera = Camera?.Camera;
            var ahead = camera != null ? -camera.GlobalTransform.Basis.Z with { Y = 0 } : Vector3.Forward;
            ahead = ahead.LengthSquared() > 1e-4f ? ahead.Normalized() : Vector3.Forward;
            var side = ahead.Cross(Vector3.Up);
            var spread = Mathf.Clamp((camera?.GlobalPosition.DistanceTo(focus) ?? 40f) * 0.9f, 20f, 90f);
            var at = focus + ahead * (float)Lerp(-0.3, 1.2) * spread + side * (float)Lerp(-1, 1) * spread;
            var bolt = _strikes++ == 0 || _random.NextDouble() < 0.7; // a storm opens with a visible bolt
            var power = (float)Lerp(0.45, 1) * Mathf.Lerp(0.6f, 1f, storm) * (bolt ? 1f : 0.6f);
            var site = StrikeSite(new Vector2(focus.X, focus.Z), spread) ?? new Vector3(at.X, HeightSampler(at.X, at.Z), at.Z);
            Strike(site, power, bolt);
            _nextStrike = gameTime + Lerp(0.6, 1.4) * Mathf.Lerp(16f, 4f, storm);
        }
        else if (storm <= 0.05f && _nextStrike < gameTime)
        {
            _nextStrike = double.MaxValue;
        }

        for (var i = _thunder.Count - 1; i >= 0; i--)
        {
            if (_thunder[i].DueRealTime > _realTime)
                continue;
            PlayThunder(_thunder[i].Volume);
            _thunder.RemoveAt(i);
        }

        for (var i = _bolts.Count - 1; i >= 0; i--)
        {
            var (bolt, born) = _bolts[i];
            var age = _realTime - born;
            if (age > 0.45)
            {
                bolt.QueueFree();
                _bolts.RemoveAt(i);
                continue;
            }

            bolt.SetInstanceShaderParameter("bolt_strength", Pulse(age));
        }

        _flashes.RemoveAll(f => _realTime - f.RealTime > 1.2);
        var flash = FlashBrightness();
        _strikeLight.Visible = flash > 0.01f && _bolts.Count > 0;
        _strikeLight.LightEnergy = flash * 5f;
    }

    /// <summary>Flicker of one strike: two or three bright pulses, then a quick decay.</summary>
    private static float Pulse(double age) => age switch
    {
        < 0.05 => 1f,
        < 0.1 => 0.2f,
        < 0.17 => 0.85f,
        < 0.22 => 0.35f,
        _ => (float)(0.6 * Math.Exp(-(age - 0.22) * 9)),
    };

    private float FlashBrightness()
    {
        var flash = 0f;
        foreach (var (time, power) in _flashes)
            flash = Mathf.Max(flash, Pulse(_realTime - time) * power);
        return flash;
    }

    private void SpawnBolt(Vector3 ground, float power)
    {
        var camera = Camera?.Camera;
        var toCamera = camera != null ? camera.GlobalPosition - ground : Vector3.Back;
        var side = Vector3.Up.Cross(toCamera).Normalized();
        if (!side.IsFinite() || side.LengthSquared() < 0.5f)
            side = Vector3.Right;

        var height = 70f + (float)Lerp(0, 30);
        var width = Mathf.Clamp(toCamera.Length() / 70f, 0.35f, 2f) * Mathf.Lerp(0.7f, 1.2f, power);
        var surface = new SurfaceTool();
        surface.Begin(Mesh.PrimitiveType.Triangles);
        AddBranch(surface, ground + new Vector3(0, height, 0), ground, side, width, 34, depth: 0);
        var mesh = surface.Commit();

        var bolt = new MeshInstance3D
        {
            Name = "Bolt",
            Mesh = mesh,
            MaterialOverride = _boltMaterial,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            IgnoreOcclusionCulling = true,
            ExtraCullMargin = height,
        };
        AddChild(bolt);
        bolt.SetInstanceShaderParameter("bolt_strength", 1f);
        _bolts.Add((bolt, _realTime));
        _strikeLight.GlobalPosition = ground + new Vector3(0, 6, 0);
    }

    /// <summary>A jagged ribbon from <paramref name="from"/> to <paramref name="to"/>, with occasional forks.</summary>
    private void AddBranch(SurfaceTool surface, Vector3 from, Vector3 to, Vector3 side, float width, int segments, int depth)
    {
        var previous = from;
        var forward = side.Cross(Vector3.Up);
        for (var i = 1; i <= segments; i++)
        {
            var t = (float)i / segments;
            var point = from.Lerp(to, t);
            if (i < segments)
            {
                var jitter = (to - from).Length() / segments * 0.9f;
                point += side * (float)Lerp(-jitter, jitter) + forward * (float)Lerp(-jitter, jitter) * 0.5f;
            }

            var w0 = width * (1f - 0.5f * (i - 1f) / segments);
            var w1 = width * (1f - 0.5f * t);
            Quad(surface, previous, point, side, w0, w1);
            if (depth < 2 && i > 2 && i < segments - 2 && _random.NextDouble() < 0.12)
            {
                var length = (to - from).Length() * (float)Lerp(0.15, 0.3);
                var direction = (to - from).Normalized() + side * (float)Lerp(-0.9, 0.9);
                AddBranch(surface, point, point + direction.Normalized() * length, side, w1 * 0.5f, 6, depth + 1);
            }

            previous = point;
        }
    }

    private static void Quad(SurfaceTool surface, Vector3 a, Vector3 b, Vector3 side, float wa, float wb)
    {
        Vector3 a0 = a - side * wa * 0.5f, a1 = a + side * wa * 0.5f, b0 = b - side * wb * 0.5f, b1 = b + side * wb * 0.5f;
        foreach (var (p, u) in new[] { (a0, 0f), (a1, 1f), (b1, 1f), (a0, 0f), (b1, 1f), (b0, 0f) })
        {
            surface.SetUV(new Vector2(u, 0));
            surface.AddVertex(p);
        }
    }

    private void PlayThunder(float volume)
    {
        if (!EnvironmentSettings.WeatherSounds)
            return; // option "Wettergeräusche" off (the flash still shows)
        if (LayerView.IsUnderground)
            volume *= 0.3f; // muffled by the rock
        var audio = AudioService.Instance;
        var entry = audio?.Library?.Pick("SND_THUNDER", _random);
        if (audio == null || entry == null)
            return;
        var stream = audio.GetStream(entry.WavePath);
        if (stream == null)
            return;
        var player = _thunderPlayers.FirstOrDefault(p => !p.Playing) ?? _thunderPlayers[0];
        player.Stream = stream;
        player.VolumeDb = Mathf.LinearToDb(Mathf.Clamp(volume * entry.Gain, 0.05f, 1f));
        player.PitchScale = (float)Lerp(0.92, 1.05);
        player.Play();
    }

    // ---- particles and sound

    private void UpdateParticles(WeatherState state)
    {
        var camera = Camera?.Camera;
        var show = camera != null && EnvironmentSettings.WeatherParticles && !LayerView.IsUnderground;
        var flakes = Mathf.Max(Mathf.Max(state.Snow, state.Ash), state.Dust * 0.9f);
        SetEmitting(_rain, show && state.Rain > 0.01f, state.Rain);
        SetEmitting(_flakes, show && flakes > 0.01f, flakes);
        if (!show)
            return;

        // The emitter is a column of air over the camera's focus, wider than the view. Particles live in world space
        // (LocalCoords off): once emitted they keep falling where they are when the camera pans or zooms, instead of
        // travelling with the screen. The column and the particle size grow with the zoom, so the screen holds a
        // similar number of drops and flakes at every distance.
        var focus = Camera!.GlobalPosition;
        var distance = camera!.GlobalPosition.DistanceTo(focus);
        var zoom = Mathf.Clamp(distance / 25f, 1f, 2.5f);
        var size = Mathf.Clamp(distance * 0.45f, 3f, 18f);
        var radius = Mathf.Clamp(distance * 1.0f, 18f, 150f);
        _anchor.GlobalPosition = focus;
        _anchor.Scale = Vector3.One;

        // With weather systems the drops and flakes fade out where the weather map has no precipitation (zoomed out, a
        // passing front rains on part of the view only). Dust is not in the map, so it is not masked.
        _rainMaterial.SetShaderParameter("local_level", UsesSystems ? Mathf.Max(state.Rain, 0.05f) : 0f);
        _flakeMaterial.SetShaderParameter("local_level", UsesSystems && state.Dust * 0.9f < Mathf.Max(state.Snow, state.Ash) ? Mathf.Max(flakes, 0.05f) : 0f);
        if (_rain.Emitting)
        {
            _rain.AmountRatio = Mathf.Clamp(state.Rain, 0f, 1f);
            var fall = RainFallSpeed * zoom;
            SetColumn(_rainProcess, radius, fall * RainLifetime, size);
            SetVelocity(_rainProcess, new Vector3(state.Wind.X, -fall, state.Wind.Y));
        }

        if (_flakes.Emitting)
        {
            _flakes.AmountRatio = Mathf.Clamp(flakes, 0f, 1f);
            var ash = state.Ash / Mathf.Max(flakes, 1e-3f);
            var dust = Mathf.Clamp(state.Dust * 0.9f / Mathf.Max(flakes, 1e-3f), 0f, 1f);
            var fall = Mathf.Lerp(Mathf.Lerp(FlakeFallSpeed, FlakeFallSpeed * 0.6f, ash), FlakeFallSpeed * 0.35f, dust) * zoom;
            SetColumn(_flakeProcess, radius, fall * FlakeLifetime, size * Mathf.Lerp(1f, 0.6f, dust));
            // Dust is blown along rather than falling.
            var drift = Mathf.Lerp(0.8f, 2.2f, dust);
            SetVelocity(_flakeProcess, new Vector3(state.Wind.X * drift, -fall, state.Wind.Y * drift));
            _flakeTint = SnowTint.Lerp(AshTint, ash).Lerp(DustTint, dust);
        }
    }

    /// <summary>
    /// Emission volume (world units, relative to the focus): a column from the ground to <paramref name="height"/>, so
    /// the view fills at every height right away; particles spawned low simply land sooner. Size applies to new particles.
    /// </summary>
    private static void SetColumn(ParticleProcessMaterial process, float radius, float height, float size)
    {
        var extents = new Vector3(radius, height * 0.5f, radius);
        if (process.EmissionBoxExtents.DistanceSquaredTo(extents) > extents.LengthSquared() * 0.0025f)
        {
            process.EmissionBoxExtents = extents;
            process.EmissionShapeOffset = new Vector3(0, height * 0.5f, 0);
        }

        if (Mathf.Abs(process.ScaleMax - size * 1.4f) > size * 0.05f)
        {
            process.ScaleMin = size * 0.6f;
            process.ScaleMax = size * 1.4f;
        }
    }

    /// <summary>Starts or stops an emitter; a fresh start pre-fills the box (preprocess) at the current density.</summary>
    private static void SetEmitting(GpuParticles3D particles, bool emitting, float ratio)
    {
        if (emitting == particles.Emitting)
            return;
        particles.Emitting = emitting;
        if (emitting)
        {
            particles.AmountRatio = Mathf.Clamp(ratio, 0f, 1f);
            particles.Restart();
        }
    }

    private static void SetVelocity(ParticleProcessMaterial process, Vector3 velocity)
    {
        var speed = velocity.Length();
        var direction = velocity / speed;
        if (process.Direction.DistanceSquaredTo(direction) > 1e-4f)
            process.Direction = direction;
        if (Mathf.Abs(process.InitialVelocityMin - speed) > speed * 0.02f)
        {
            process.InitialVelocityMin = speed * 0.92f;
            process.InitialVelocityMax = speed * 1.08f;
        }
    }

    /// <summary>The precipitation's brightness as last set (the QA's daylight checks read it).</summary>
    public float Brightness { get; private set; }

    /// <summary>Brightness of the precipitation (it is unshaded): follows daylight and its day factor (<see cref="DayCycle.PrecipitationBrightness"/>), lightning flashes it.</summary>
    public void SetBrightness(float brightness)
    {
        Brightness = brightness;
        _rainMaterial.SetShaderParameter("tint", new Color(0.72f, 0.77f, 0.86f) * brightness);
        _flakeMaterial.SetShaderParameter("tint", _flakeTint * brightness);
    }

    private void UpdateAudio(WeatherState state, double delta)
    {
        var audio = AudioService.Instance;
        if (audio == null)
            return;
        _rainLoop ??= CreateLoop(audio, "special\\rain.wav", "RainLoop");
        _windLoop ??= CreateLoop(audio, "special\\wind.wav", "WindLoop");
        // Underground, or with the option "Wettergeräusche" off, the loops fade out.
        var outside = LayerView.IsUnderground || !EnvironmentSettings.WeatherSounds ? 0f : 1f;
        Fade(_rainLoop, Mathf.Clamp(state.Rain * 0.9f + state.Storm * 0.2f, 0f, 1f) * outside, delta);
        var wind = Mathf.Clamp((state.Wind.Length() - 1.2f) / 5f, 0f, 1f) * 0.8f + state.Snow * 0.15f;
        Fade(_windLoop, Mathf.Clamp(wind, 0f, 1f) * outside, delta);
    }

    private AudioStreamPlayer? CreateLoop(AudioService audio, string wave, string name)
    {
        var stream = audio.GetStream(wave, loop: true);
        if (stream == null)
            return null;
        var player = new AudioStreamPlayer { Name = name, Stream = stream, Bus = AudioBuses.Effects, VolumeDb = -80f };
        AddChild(player);
        return player;
    }

    private static void Fade(AudioStreamPlayer? player, float target, double delta)
    {
        if (player == null)
            return;
        var current = player.Playing ? Mathf.DbToLinear(player.VolumeDb) : 0f;
        var next = Mathf.MoveToward(current, target, (float)delta * 0.4f);
        if (next <= 0.001f)
        {
            if (player.Playing)
                player.Stop();
            return;
        }

        player.VolumeDb = Mathf.LinearToDb(next);
        if (!player.Playing)
            player.Play();
    }

    private static (GpuParticles3D, ParticleProcessMaterial, ShaderMaterial) CreateRain()
    {
        var material = WeatherShaders.Material(WeatherShaders.Rain);
        var process = new ParticleProcessMaterial
        {
            EmissionShape = ParticleProcessMaterial.EmissionShapeEnum.Box,
            EmissionBoxExtents = new Vector3(1.3f, 0.95f, 1.3f),
            Direction = Vector3.Down,
            Spread = 1.5f,
            InitialVelocityMin = RainFallSpeed * 0.92f,
            InitialVelocityMax = RainFallSpeed * 1.08f,
            Gravity = Vector3.Zero,
            ScaleMin = 0.7f,
            ScaleMax = 1.3f,
            ParticleFlagAlignY = true,
        };
        var particles = new GpuParticles3D
        {
            Name = "Rain",
            Amount = RainAmount,
            Lifetime = RainLifetime,
            Preprocess = RainLifetime,
            ProcessMaterial = process,
            DrawPass1 = new QuadMesh { Size = Vector2.One, Material = material },
            // World space: drops keep falling where they were emitted when the camera moves.
            LocalCoords = false,
            VisibilityAabb = WorldColumnBounds,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            Emitting = false,
            AmountRatio = 0f,
        };
        return (particles, process, material);
    }

    private static (GpuParticles3D, ParticleProcessMaterial, ShaderMaterial) CreateFlakes()
    {
        var material = WeatherShaders.Material(WeatherShaders.Flake);
        var process = new ParticleProcessMaterial
        {
            EmissionShape = ParticleProcessMaterial.EmissionShapeEnum.Box,
            EmissionBoxExtents = new Vector3(1.3f, 0.95f, 1.3f),
            Direction = Vector3.Down,
            Spread = 25f,
            InitialVelocityMin = FlakeFallSpeed * 0.8f,
            InitialVelocityMax = FlakeFallSpeed * 1.2f,
            Gravity = Vector3.Zero,
            ScaleMin = 0.6f,
            ScaleMax = 1.4f,
            TurbulenceEnabled = true,
            TurbulenceNoiseStrength = 1.5f,
            TurbulenceNoiseScale = 0.6f,
            TurbulenceNoiseSpeedRandom = 0.3f,
            TurbulenceInfluenceMin = 0.01f,
            TurbulenceInfluenceMax = 0.04f,
        };
        var particles = new GpuParticles3D
        {
            Name = "Flakes",
            Amount = FlakeAmount,
            Lifetime = FlakeLifetime,
            Preprocess = FlakeLifetime,
            ProcessMaterial = process,
            DrawPass1 = new QuadMesh { Size = Vector2.One, Material = material },
            // World space: flakes drift down where they were emitted instead of travelling with the screen.
            LocalCoords = false,
            VisibilityAabb = WorldColumnBounds,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            Emitting = false,
            AmountRatio = 0f,
        };
        return (particles, process, material);
    }
}
