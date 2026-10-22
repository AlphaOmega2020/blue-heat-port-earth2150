using Godot;

namespace Earth2150.Atmosphere;

/// <summary>Kinds of weather system that drift across a map.</summary>
public enum WeatherKind
{
    /// <summary>A long band of rain (snow on winter maps) moving broadside across the map.</summary>
    RainFront,
    /// <summary>A round thunderstorm cell: heavy rain, gusts, lightning.</summary>
    Thunderstorm,
    /// <summary>A fast, short snow shower (winter maps).</summary>
    SnowSquall,
    /// <summary>A wall of blown dust and sand (desert maps).</summary>
    DustStorm,
    /// <summary>Ash trailing downwind from a vent (volcanic maps).</summary>
    AshPlume,
    /// <summary>Fog lying in low ground around dawn.</summary>
    FogBank,
    /// <summary>A mission script's Rain/Snow/Storm request, where the script put it.</summary>
    Scripted,
}

/// <summary>
/// One weather system at one moment: an ellipse round <see cref="Center"/>, <see cref="Length"/> along
/// <see cref="Axis"/> and <see cref="Width"/> across (half axes, cells), bowed sideways by <see cref="Bend"/>.
/// </summary>
public struct WeatherCell
{
    public WeatherKind Kind;
    public Precipitation Precipitation;
    public Vector2 Center, Axis, Velocity;
    public float Length, Width, Bend;
    /// <summary>Growth and decay 0..1 now.</summary>
    public float Strength;
    /// <summary>Precipitation (or dust, ash, fog) at the core, 0..1.</summary>
    public float Intensity;
    public float Storm, StormPower;
    public int Seed;

    /// <summary>Core influence 0..1 at a world X/Z point, and the wider cloud shield.</summary>
    public readonly (float Core, float Cloud) At(Vector2 p)
    {
        var d = p - Center;
        var along = d.Dot(Axis);
        var across = d.X * -Axis.Y + d.Y * Axis.X;
        float r;
        if (Kind == WeatherKind.AshPlume)
        {
            // From the vent downwind, widening as it goes.
            var t = along / Length;
            var w = Width * (0.25f + 0.75f * Mathf.Clamp(t, 0f, 1f));
            r = along < 0 ? d.Length() / (Width * 0.25f) : Mathf.Max(t, Mathf.Abs(across) / w);
        }
        else
        {
            var u = Mathf.Clamp(along / Length, -1f, 1f);
            across -= Bend * Width * (1f - u * u);
            r = Mathf.Sqrt(along * along / (Length * Length) + across * across / (Width * Width));
        }

        var core = 1f - Mathf.SmoothStep(0.3f, 1f, r);
        var cloud = 1f - Mathf.SmoothStep(0.45f, 1.7f, r);
        return (core * Strength, cloud * Strength);
    }

    /// <summary>Radius of the area it touches (cells), for quick rejection.</summary>
    public readonly float Reach => (Kind == WeatherKind.AshPlume ? Length + Width : Mathf.Max(Length, Width) * 1.8f) + Width * Mathf.Abs(Bend);
}

/// <summary>The weather at one place: what someone standing there sees.</summary>
public struct WeatherSample
{
    public float Rain, Snow, Ash, Dust, Fog, Storm, Cloud;
    public Vector2 Wind;
    public readonly float Precipitation => Mathf.Max(Rain, Mathf.Max(Snow, Ash));
}

/// <summary>
/// The level's weather systems as a pure function of the level seed, its climate and game time (seconds of simulation
/// time): nothing is stored, so every peer, every replay and every reload sees the same systems at the same tick.
/// Systems are drawn from time slots per kind (hash of seed, kind and slot), form, drift with the prevailing wind,
/// and decay. Presentation only: never feeds back into the simulation.
/// </summary>
public sealed class WeatherField
{
    private readonly record struct Spawner(WeatherKind Kind, double Interval, double Chance, double MaxLife);

    private readonly Climate _climate;
    private readonly Vector2 _map;
    private readonly int _seed;
    private readonly Spawner[] _spawners;
    private readonly List<WeatherCell> _cells = [];
    private readonly Vector2 _vent;
    private readonly float _windAngle, _windSpeed;

    /// <summary>Extra systems (mission scripts, tests) with their own time envelopes.</summary>
    public List<(WeatherFront Front, WeatherCell Shape)> Extra { get; } = [];
    /// <summary>Random climate systems on (option "Wetter"); off leaves only <see cref="Extra"/>.</summary>
    public bool Random { get; set; } = true;
    /// <summary>Forces fog banks regardless of the hour (tests).</summary>
    public bool AlwaysFog { get; set; }
    /// <summary>Base cloud cover of the climate (fair-weather cumulus).</summary>
    public float BaseCloud { get; }
    public IReadOnlyList<WeatherCell> Cells => _cells;
    public Vector2 MapSize => _map;

    public WeatherField(Climate climate, Vector2 mapCells, int seed)
    {
        _climate = climate;
        _map = mapCells;
        _seed = seed;
        _windAngle = Hash01(seed, 7, 0) * Mathf.Tau;
        _windSpeed = climate.Weather == Precipitation.None ? 2.2f : 1.4f + Hash01(seed, 7, 1) * 0.8f;
        _vent = new Vector2(Hash01(seed, 9, 0), Hash01(seed, 9, 1)) * mapCells * 0.6f + mapCells * 0.2f;
        var size = Mathf.Max(mapCells.X, mapCells.Y) / 128f;
        _spawners = climate.Weather switch
        {
            Precipitation.Snow => [new(WeatherKind.SnowSquall, 260, 0.75, 260), new(WeatherKind.RainFront, 700, 0.6, 420 * size), new(WeatherKind.FogBank, 420, 0.8, 900)],
            Precipitation.Ash => [new(WeatherKind.AshPlume, 520, 0.85, 480), new(WeatherKind.FogBank, 600, 0.4, 900)],
            Precipitation.None => [new(WeatherKind.DustStorm, 600, 0.7, 330 * size), new(WeatherKind.FogBank, 900, 0.2, 700)],
            _ => [
                new(WeatherKind.RainFront, 720 / Math.Max(climate.WeatherShare * 3, 0.3), 0.75, 420 * size),
                new(WeatherKind.Thunderstorm, 900 / Math.Max(climate.StormChance * 2.5, 0.25), 0.8, 330),
                new(WeatherKind.FogBank, 420, 0.75, 900),
            ],
        };
        BaseCloud = climate.Weather switch
        {
            Precipitation.Snow => 0.42f,
            Precipitation.Ash => 0.35f,
            Precipitation.None => 0.06f,
            _ => 0.22f + climate.WeatherShare * 0.3f,
        };
    }

    /// <summary>Prevailing wind (cells per second, Godot X/Z) at game time t: veers and gusts slowly.</summary>
    public Vector2 WindAt(double t)
    {
        var angle = _windAngle + 0.35f * Mathf.Sin((float)(t / 1300.0) + _seed % 7);
        var speed = _windSpeed * (1f + 0.25f * Mathf.Sin((float)(t / 410.0) + _seed % 5));
        return new Vector2(Mathf.Sin(angle), -Mathf.Cos(angle)) * speed;
    }

    /// <summary>How far the cloud deck has drifted by game time t (cells): the integral of the mean wind.</summary>
    public Vector2 CloudOffset(double t) => -new Vector2(Mathf.Sin(_windAngle), -Mathf.Cos(_windAngle)) * _windSpeed * (float)(t % 1e6);

    /// <summary>Recomputes the systems alive at game time t; <paramref name="hour"/> is the clock (fog banks form around dawn).</summary>
    public void Update(double t, float hour)
    {
        _cells.Clear();
        if (Random)
        {
            for (var s = 0; s < _spawners.Length; s++)
            {
                var spawner = _spawners[s];
                var first = (long)Math.Floor((t - spawner.MaxLife) / spawner.Interval) - 1;
                var last = (long)Math.Floor(t / spawner.Interval);
                for (var k = Math.Max(first, 0); k <= last; k++)
                {
                    if (Make(spawner, s, k, t, hour) is { } cell)
                        _cells.Add(cell);
                }
            }
        }

        foreach (var (front, shape) in Extra)
        {
            var envelope = front.Envelope(t);
            if (envelope <= 0f)
                continue;
            var cell = shape;
            cell.Strength = envelope;
            if (cell.Velocity != Vector2.Zero)
                cell.Center += cell.Velocity * (float)(t - front.Start);
            _cells.Add(cell);
        }

        Extra.RemoveAll(e => e.Front.End < t);
    }

    private WeatherCell? Make(Spawner spawner, int index, long slot, double t, float hour)
    {
        float H(int i) => Hash01(_seed, index * 1000 + 17, slot * 31 + i);
        if (H(0) > spawner.Chance)
            return null;
        var born = (slot + 0.1 + 0.8 * H(1)) * spawner.Interval;
        if (born < 70 || t < born)
            return null; // games start calm
        var life = spawner.MaxLife * (0.7 + 0.3 * H(2));
        var age = t - born;
        if (age > life)
            return null;
        var up = life * 0.22;
        var down = life * 0.3;
        var strength = (float)(age < up ? age / up : age > life - down ? (life - age) / down : 1.0);
        strength = Mathf.SmoothStep(0f, 1f, strength);

        var wind = WindAt(born);
        var heading = wind.Normalized();
        var side = new Vector2(-heading.Y, heading.X);
        var mapCenter = _map * 0.5f;
        var span = _map.Length();
        var speed = wind.Length() * (0.8f + 0.5f * H(3));
        var velocity = heading * speed;
        // Placed so that the system crosses the middle part of the map during its life.
        var start = mapCenter + side * (H(4) - 0.5f) * span * 0.6f - velocity * (float)(life * (0.35 + 0.3 * H(5)));
        var cell = new WeatherCell
        {
            Kind = spawner.Kind,
            Center = start + velocity * (float)age,
            Velocity = velocity,
            Strength = strength,
            Seed = (int)(slot * 7919 + index),
        };
        var size = Mathf.Max(_map.X, _map.Y);
        switch (spawner.Kind)
        {
            case WeatherKind.RainFront:
                cell.Precipitation = _climate.Weather == Precipitation.Snow ? Precipitation.Snow : Precipitation.Rain;
                cell.Axis = side; // broadside to its motion
                cell.Length = size * (0.45f + 0.35f * H(6));
                cell.Width = 14f + 14f * H(7);
                cell.Bend = (H(8) - 0.5f) * 1.6f;
                cell.Intensity = 0.55f + 0.4f * H(9);
                cell.Storm = H(10) < _climate.StormChance * 0.5f ? 0.35f : 0f;
                cell.StormPower = 0.6f;
                break;
            case WeatherKind.Thunderstorm:
                cell.Precipitation = Precipitation.Rain;
                cell.Axis = heading;
                cell.Length = 16f + 10f * H(6);
                cell.Width = cell.Length * (0.7f + 0.3f * H(7));
                cell.Intensity = 0.85f + 0.15f * H(9);
                cell.Storm = 0.6f + 0.4f * H(10);
                cell.StormPower = 0.6f + 0.4f * H(11);
                cell.Velocity *= 1.2f;
                cell.Center = start + cell.Velocity * (float)age;
                break;
            case WeatherKind.SnowSquall:
                cell.Precipitation = Precipitation.Snow;
                cell.Axis = heading;
                cell.Length = 24f + 18f * H(6);
                cell.Width = 14f + 10f * H(7);
                cell.Intensity = 0.6f + 0.4f * H(9);
                cell.Velocity *= 1.5f;
                cell.Center = start + cell.Velocity * (float)age;
                break;
            case WeatherKind.DustStorm:
                cell.Axis = side;
                cell.Length = size * (0.35f + 0.3f * H(6));
                cell.Width = 22f + 18f * H(7);
                cell.Bend = (H(8) - 0.5f) * 0.8f;
                cell.Intensity = 0.6f + 0.4f * H(9);
                cell.Velocity *= 1.6f;
                cell.Center = start + cell.Velocity * (float)age;
                break;
            case WeatherKind.AshPlume:
                // A vent somewhere on the map puffs up and trails ash downwind.
                cell.Precipitation = Precipitation.Ash;
                cell.Center = _vent + new Vector2(H(6) - 0.5f, H(7) - 0.5f) * size * 0.3f;
                cell.Axis = WindAt(t).Normalized();
                cell.Velocity = Vector2.Zero;
                cell.Length = Mathf.Min((float)age * speed * 1.2f + 10f, size * 0.9f);
                cell.Width = 22f + 14f * H(8);
                cell.Intensity = 0.55f + 0.4f * H(9);
                break;
            case WeatherKind.FogBank:
            {
                var dawn = AlwaysFog ? 1f : Dawn(hour);
                if (dawn <= 0.01f)
                    return null;
                cell.Axis = side;
                cell.Length = size * (0.3f + 0.3f * H(6));
                cell.Width = size * (0.2f + 0.2f * H(7));
                cell.Intensity = (0.6f + 0.4f * H(9)) * dawn;
                cell.Velocity *= 0.15f;
                cell.Center = mapCenter + new Vector2(H(10) - 0.5f, H(11) - 0.5f) * size * 0.6f + cell.Velocity * (float)age;
                break;
            }
        }

        return cell;
    }

    /// <summary>Fog weather around sunrise: from three hours before to three after, strongest an hour after.</summary>
    private float Dawn(float hour)
    {
        var x = hour - (_climate.SunriseHour + 1f);
        if (x < -4f || x > 3f)
            return 0f;
        return x < 0 ? Mathf.SmoothStep(-4f, 0f, x) : 1f - Mathf.SmoothStep(0f, 3f, x);
    }

    /// <summary>The weather at a world X/Z point, from the systems of the last <see cref="Update"/>.</summary>
    public WeatherSample Sample(Vector2 p, Vector2 wind)
    {
        var s = new WeatherSample { Wind = wind, Cloud = BaseCloud };
        foreach (var cell in _cells)
        {
            if (Mathf.Abs(p.X - cell.Center.X) > cell.Reach || Mathf.Abs(p.Y - cell.Center.Y) > cell.Reach)
                continue;
            var (core, cloud) = cell.At(p);
            if (cloud <= 0f)
                continue;
            var amount = core * cell.Intensity;
            switch (cell.Kind)
            {
                case WeatherKind.DustStorm:
                    s.Dust = Mathf.Max(s.Dust, amount);
                    s.Wind += cell.Velocity.Normalized() * 4f * core;
                    continue;
                case WeatherKind.FogBank:
                    s.Fog = Mathf.Max(s.Fog, amount);
                    continue;
            }

            switch (cell.Precipitation)
            {
                case Precipitation.Rain: s.Rain = Mathf.Max(s.Rain, amount); break;
                case Precipitation.Snow: s.Snow = Mathf.Max(s.Snow, amount); break;
                case Precipitation.Ash: s.Ash = Mathf.Max(s.Ash, amount); break;
            }

            s.Storm = Mathf.Max(s.Storm, cell.Storm * core);
            s.Cloud = Mathf.Max(s.Cloud, cloud * Mathf.Lerp(0.7f, 1f, Mathf.Max(cell.Intensity, cell.Storm)));
            s.Wind += cell.Velocity * 0.6f * core + cell.Velocity.Normalized() * cell.Storm * 3f * core;
        }

        return s;
    }

    /// <summary>Deterministic hash → [0, 1).</summary>
    public static float Hash01(int seed, int a, long b)
    {
        var h = (ulong)(uint)seed * 0x9E3779B97F4A7C15UL ^ (ulong)(uint)a * 0xC2B2AE3D27D4EB4FUL ^ (ulong)b * 0x165667B19E3779F9UL;
        h ^= h >> 33;
        h *= 0xFF51AFD7ED558CCDUL;
        h ^= h >> 33;
        h *= 0xC4CEB9FE1A85EC53UL;
        h ^= h >> 33;
        return (h >> 40) / (float)(1UL << 24);
    }
}
