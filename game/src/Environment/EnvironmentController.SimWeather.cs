using Earth2150.Simulation;
using Earth2150.World;
using Godot;
using SimWeatherKind = Earth2150.Simulation.WeatherKind;

namespace Earth2150.Atmosphere;

/// <summary>
/// The simulation's weather (Simulation.SimWorld.Weather: the mission scripts' Rain, Snow, Storm, Wind, MeteorRain,
/// Meteor, Lighting and the LC weather control centres) shown by the weather system: every rain, snow and wind front of
/// the world in view gets a visual front with the same envelope and place (rain and snow clouds follow the wind as they
/// drift), and every lightning strike the simulation applies is drawn where it hit, with flash and thunder. The random
/// climate weather stays presentation only; thunderstorms of the simulation strike only where the simulation says.
/// </summary>
public partial class EnvironmentController
{
    private readonly Dictionary<int, (WeatherFront Visual, int X, int Y)> _simFronts = [];
    private SimulationView? _simEventsView;
    private readonly HashSet<int> _seenFronts = [];

    /// <summary>Called every frame (_Process): visual fronts for the simulation's, and its strikes' events.</summary>
    private void SyncSimWeather()
    {
        if (_simEventsView != _view)
        {
            if (_simEventsView != null)
                _simEventsView.TickEvents -= OnSimWeatherEvents;
            _simEventsView = _view;
            if (_view != null)
                _view.TickEvents += OnSimWeatherEvents;
            foreach (var (visual, _, _) in _simFronts.Values)
                _weather.RemoveFront(visual);
            _simFronts.Clear();
        }

        if (_view?.World is not { } world)
            return;
        _seenFronts.Clear();
        foreach (var front in world.WeatherFronts)
        {
            if (front.Kind is not (SimWeatherKind.Rain or SimWeatherKind.Snow or SimWeatherKind.Wind))
                continue;
            _seenFronts.Add(front.Id);
            if (_simFronts.TryGetValue(front.Id, out var known) && known.X == front.X && known.Y == front.Y)
                continue;
            if (known.Visual != null)
                _weather.RemoveFront(known.Visual);
            var visual = VisualFront(world, front);
            _weather.AddFront(visual);
            _simFronts[front.Id] = (visual, front.X, front.Y);
        }

        if (_simFronts.Count == _seenFronts.Count)
            return;
        foreach (var id in _simFronts.Keys.Where(id => !_seenFronts.Contains(id)).ToList())
        {
            _weather.RemoveFront(_simFronts[id].Visual);
            _simFronts.Remove(id);
        }
    }

    /// <summary>A visual front for a simulation front (its envelope in weather seconds; rain and snow centred on their cloud).</summary>
    private WeatherFront VisualFront(SimWorld world, WeatherFrontState front)
    {
        double Seconds(int ticks) => ticks / (double)SimWorld.TicksPerSecond * _weatherSpeed;
        var start = _weatherTime - Seconds(front.Elapsed);
        var stormy = front.Kind == SimWeatherKind.Rain && world.WeatherFronts.Any(f => f.Group == front.Group && f.Kind == SimWeatherKind.Storm);
        return front.Kind switch
        {
            SimWeatherKind.Wind => new WeatherFront
            {
                Wind = front.Intensity * 0.7f, WindAngle = front.Angle / 256f * Mathf.Tau,
                Start = start, Up = Seconds(front.Up), Hold = Seconds(front.Const), Down = Seconds(front.Down), Scripted = true,
            },
            _ => new WeatherFront
            {
                Precipitation = front.Kind == SimWeatherKind.Snow ? Precipitation.Snow : Precipitation.Rain,
                Intensity = Mathf.Clamp(front.Intensity / 10f, 0.05f, 1f),
                // Gusts for a thunderstorm's rain; its lightning comes from the simulation (OnSimWeatherEvents).
                Wind = front.Kind == SimWeatherKind.Rain ? (stormy ? 3f : 1.5f) : 1f,
                WindAngle = Mathf.Pi * 0.75f,
                Center = new Vector2(front.X + SimWorld.CloudBlock / 2f, front.Y + SimWorld.CloudBlock / 2f),
                Range = Math.Max(front.Range, 1),
                Start = start, Up = Seconds(front.Up), Hold = Seconds(front.Const), Down = Seconds(front.Down), Scripted = true,
            },
        };
    }

    private void OnSimWeatherEvents(IReadOnlyList<SimEvent> events)
    {
        foreach (var e in events)
        {
            if (e is not LightningStruck strike)
                continue;
            float x = strike.At.X.ToFloat(), z = strike.At.Y.ToFloat();
            var height = _view?.HeightSampler(x, z) ?? strike.Height.ToFloat();
            // Brighter bolts for the stronger lightning (WEATHER_LIGHTNING_FIRST .. 5).
            var power = strike.MissileType.EndsWith("FIRST", StringComparison.OrdinalIgnoreCase) ? 0.6f
                : char.IsDigit(strike.MissileType[^1]) ? Mathf.Clamp(0.5f + (strike.MissileType[^1] - '0') * 0.1f, 0.6f, 1f) : 0.7f;
            _weather.Strike(new Vector3(x, height, z), power);
        }
    }
}
