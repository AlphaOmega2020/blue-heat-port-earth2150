using Earth2150.Simulation.Math;
using Earth2150.Simulation.Units;

namespace Earth2150.Simulation;

/// <summary>Kinds of weather fronts (the original's weather entries, kind byte +4: 0 rain, 1 snow, 2 storm, 3 meteor rain, 4 wind).</summary>
public enum WeatherKind
{
    Rain,
    Snow,
    /// <summary>Lightning strikes (with a rain front of the same group: a thunderstorm).</summary>
    Storm,
    MeteorRain,
    Wind,
}

/// <summary>
/// One weather front as the original's weather manager keeps it (Earth2150.exe 0x56E270 and following): a centre and a
/// range, up, constant and down times in ticks, an intensity and, for storms and meteor showers, a power. Rain and snow
/// fronts are kept in 4-cell blocks like the original's cloud map and drift with the wind.
/// </summary>
public sealed class WeatherFrontState
{
    public required int Id { get; init; }
    /// <summary>Fronts made together share it (a thunderstorm's rain and lightning); clear sky removes the whole group.</summary>
    public int Group { get; init; }
    public required WeatherKind Kind { get; init; }
    /// <summary>The player whose weather control made it (kill credit, statistics), or the neutral owner for scripts.</summary>
    public int Owner { get; init; } = SimWorld.NeutralOwner;
    /// <summary>The weather control centre that made it, or 0.</summary>
    public int ShooterId { get; init; }
    /// <summary>Centre in cells (rain and snow: the drifting cloud's centre, in cells, a multiple of 4).</summary>
    public int X { get; internal set; }
    public int Y { get; internal set; }
    /// <summary>Range in cells (rain and snow: their cloud covers range / 4 blocks).</summary>
    public int Range { get; init; }
    public int Up { get; init; }
    public int Const { get; init; }
    public int Down { get; init; }
    /// <summary>The scripts' intensity 1..10.</summary>
    public int Intensity { get; init; }
    /// <summary>Storm and meteor power 1..10 (picks the strength of each strike).</summary>
    public int Power { get; init; }
    /// <summary>Wind: the direction it blows to; meteor rain: where the meteors come from (0 north, 64 east, 128 south, 192 west).</summary>
    public int Angle { get; internal set; }
    /// <summary>Meteor rain: steepness of the meteors' fall (48..64; 64 straight down).</summary>
    public int Slant { get; internal set; }
    public int Elapsed { get; internal set; }
    internal int NextEvent { get; set; }
    internal int LastDrift { get; set; }
    internal int DriftX { get; set; }
    internal int DriftY { get; set; }
    internal uint Rng { get; set; }

    public int Duration => Up + Const + Down;

    /// <summary>Strength now: rising over <see cref="Up"/>, held, falling over <see cref="Down"/> (0x56DF83).</summary>
    public int Current(int scale)
    {
        if (Elapsed <= Up)
            return Up <= 0 ? scale : scale * Elapsed / Up;
        if (Elapsed <= Up + Const)
            return scale;
        return Down <= 0 ? 0 : System.Math.Max(scale * (Duration - Elapsed) / Down, 0);
    }
}

/// <summary>A lightning bolt struck (presentation: the bolt, flash and thunder; the hit is applied).</summary>
public sealed record LightningStruck(int Tick, FixVec2 At, Fix Height, string MissileType) : SimEvent(Tick);

/// <summary>A weather control centre made weather (presentation and messages).</summary>
public sealed record WeatherMade(int Tick, int BuildingId, int Player, WeatherOrder Order, int X, int Y) : SimEvent(Tick);

/// <summary>
/// The weather's gameplay (Earth2150.exe, read 2026-10-22; docs/formats/PAR.md "Super weapons"): fronts from mission
/// scripts (Rain, Snow, Storm, Wind, MeteorRain, Meteor, Lighting) and from LC weather control centres (LCBWC).
/// <list type="bullet">
/// <item>Rain and snow fronts lay clouds on a map of 4-cell blocks (density intensity × 255 / 10, the outer rings 75 %
/// and 50 %; 0x56F1B0) that drift with the wind. Clouds dim LC solar cells to 40 % + 60 % × (255 − density) / 255
/// (0x423020). Where it snows (a snow front exists and the density is at least 204) units see one sight level less
/// (0x40EE4D). Rain has no other effect on play.</item>
/// <item>Storms strike lightning at a random point within their range, moved to the highest ground within 4 to 8
/// cells (0x570120), every rand % d + d / 2 ticks with d = 400 / (range × intensity) (0x56DFAF); meteor showers drop a
/// meteor every rand % d + d / 2 ticks with d = 500 / (range × intensity). A strike's power picks one of the five
/// lightning or meteor missiles from the original's table (0x74947C; power 5: 80 % the weakest, 15 % the second,
/// 5 % the third). Lightning hits what stands there; meteors hit an area. Both hit everyone.</item>
/// <item>Wind blows the clouds (one block per 1024 × 4 / intensity ticks).</item>
/// <item>A weather control centre charges for 18,000 ticks (15 minutes, scaled by its owner's power ratio here);
/// rain, snow and wind need half the charge, a thunderstorm, a meteor shower and clear sky the full one, and each uses
/// all of it (0x4273F0, 0x4247DA). What the level's season allows (0x568150): snow in winter (0), rain and storms in
/// the seasons 1-3, meteors in 5-7, wind everywhere but 7, clear sky only over a rain or snow cloud.</item>
/// </list>
/// Strike positions and powers use each front's own random sequence (the original's rand() formula, seeded from the
/// world seed and the front id), so the weather is deterministic and leaves the world's random generator alone.
/// </summary>
public sealed partial class SimWorld
{
    /// <summary>A weather control centre's full charge (0x4274A1: 18,000 ticks).</summary>
    public const int WeatherFullCharge = 18000;
    /// <summary>Charge rain, snow and wind need (0x424813: 9,000 ticks).</summary>
    public const int WeatherHalfCharge = 9000;
    /// <summary>The centre's animation before the weather starts (assumption).</summary>
    public const int WeatherExecuteTicks = 20;
    /// <summary>Cloud density from which it rains or snows at a block (0x5683FB: 0xCC).</summary>
    public const int PrecipitationDensity = 0xCC;
    /// <summary>Cells per cloud block (the original's 64 × 64 weather map over 256 cells).</summary>
    public const int CloudBlock = 4;

    /// <summary>
    /// The level's season (the original's climate byte 0x78B098, the campaigns' SetSeason): 0 winter, 1 early spring,
    /// 2 spring, 3 summer, 4 desert, 5 volcanos, 6 lava pits, 7 city ruins. The TEREN tile set number minus one.
    /// </summary>
    public int Season { get; set; } = 3;

    /// <summary>The lightning and meteor missiles (set by the game layer).</summary>
    public WeatherRules WeatherRules { get; set; } = new();

    private readonly List<WeatherFrontState> _fronts = [];
    private byte[]? _clouds;
    private int _cloudsWidth, _cloudsHeight;
    private int[]? _cloudSums;
    private int _nextFrontId = 1;
    private int _windX, _windY;

    /// <summary>The weather fronts in effect, oldest first.</summary>
    public IReadOnlyList<WeatherFrontState> WeatherFronts => _fronts;

    /// <summary>The wind now (the original's units: intensity × direction; one block per 4096 / |wind| ticks).</summary>
    public (int X, int Y) Wind => (_windX, _windY);

    // ---------------------------------------------------------------- what the season allows (0x568150..0x5681A0)

    public bool SeasonAllows(WeatherOrder order) => order switch
    {
        WeatherOrder.Snow => Season == 0,
        WeatherOrder.Rain or WeatherOrder.RainStorm => Season is >= 1 and <= 3,
        WeatherOrder.MeteorRain => Season is >= 5 and <= 7,
        WeatherOrder.Wind => Season != 7,
        WeatherOrder.ClearSky => Season is >= 0 and <= 3,
        _ => false,
    };

    /// <summary>Charge an order needs (half for rain, snow and wind, full for the others).</summary>
    public static int WeatherChargeFor(WeatherOrder order) => order is WeatherOrder.Rain or WeatherOrder.Snow or WeatherOrder.Wind
        ? WeatherHalfCharge
        : WeatherFullCharge;

    /// <summary>A weather control centre's charge in ticks (0..18,000).</summary>
    public int WeatherCharge(Unit building) => SuperStateOf(building) is { Phase: SuperPhase.Charging } state
        ? System.Math.Min(state.Charge.FloorToInt(), WeatherFullCharge)
        : 0;

    /// <summary>Why <paramref name="building"/> cannot make <paramref name="order"/> at the cell now, or null.</summary>
    public string? WeatherProblem(Unit building, WeatherOrder order, int x, int y)
    {
        if (building is not { IsAlive: true, UnderConstruction: false } || building.Stats.Structure?.Super is not { Kind: SuperWeaponKind.WeatherControl })
            return "not a weather control centre";
        if (!SeasonAllows(order))
            return "not in this climate";
        if (SuperStateOf(building) is not { Phase: SuperPhase.Charging } state || state.Charge < Fix.FromInt(WeatherChargeFor(order)))
            return "not charged";
        if (!Nav.InBounds(x, y))
            return "outside the map";
        if (order == WeatherOrder.ClearSky && CloudGroupsAt(x, y).Count == 0)
            return "no clouds there";
        return null;
    }

    private void OrderWeather(WeatherControlCommand command)
    {
        if (Find(command.BuildingId) is not { IsAlive: true } building || building.Owner != command.Player)
            return;
        if (WeatherProblem(building, command.Order, command.X, command.Y) is { } problem)
        {
            Reject(command.Player, problem);
            return;
        }

        var state = StateFor(building, building.Stats.Structure!.Super!);
        state.Phase = SuperPhase.Executing;
        state.Ticks = WeatherExecuteTicks;
        state.Order = command.Order;
        state.Target = (command.X, command.Y);
    }

    /// <summary>A weather control centre's cycle (0x4273F0): charging, then making the ordered weather.</summary>
    private void UpdateWeatherControl(Unit building, SuperWeaponState state)
    {
        switch (state.Phase)
        {
            case SuperPhase.Charging:
                if (state.Charge < Fix.FromInt(WeatherFullCharge))
                    state.Charge = Fix.Min(state.Charge + PowerRatioOf(building), Fix.FromInt(WeatherFullCharge));
                break;
            case SuperPhase.Executing:
                if (--state.Ticks > 0)
                    break;
                if (state.Target is { } target)
                    MakeWeather(building, state.Order, target.X, target.Y);
                state.Target = null;
                state.Charge = Fix.Zero;
                state.Phase = SuperPhase.Charging;
                break;
            default:
                state.Phase = SuperPhase.Charging;
                break;
        }
    }

    /// <summary>The weather a centre makes (0x434770; the original's parameters).</summary>
    private void MakeWeather(Unit building, WeatherOrder order, int x, int y)
    {
        var owner = building.Owner;
        switch (order)
        {
            case WeatherOrder.Rain:
                AddFront(WeatherKind.Rain, x, y, 30, 300, 2000, 300, 10, 0, owner, building.Id);
                break;
            case WeatherOrder.Snow:
                AddFront(WeatherKind.Snow, x, y, 30, 300, 2000, 300, 10, 0, owner, building.Id);
                break;
            case WeatherOrder.RainStorm:
                AddStorm(x, y, 30, 300, 1200, 300, 10, 2, 5, owner, building.Id);
                break;
            case WeatherOrder.MeteorRain:
                AddFront(WeatherKind.MeteorRain, x, y, 30, 300, 1200, 300, 2, 5, owner, building.Id);
                break;
            case WeatherOrder.Wind:
            {
                var (bx, by) = building.Position.Cell;
                AddWind(300, 1200, 300, 10, Angle256(x - bx, y - by));
                break;
            }
            case WeatherOrder.ClearSky:
                ClearSky(x, y);
                break;
        }

        _events.Add(new WeatherMade(Tick, building.Id, owner, order, x, y));
    }

    /// <summary>Direction of a vector in 256ths of a turn, 0 north (−Y), 64 east, 128 south, 192 west.</summary>
    private static int Angle256(int dx, int dy) =>
        dx == 0 && dy == 0 ? 0 : ((BinaryAngle.Atan2(Fix.FromInt(dy), Fix.FromInt(dx)) >> 8) + 64) & 255;

    // ---------------------------------------------------------------- the mission scripts' weather natives

    /// <summary>Rain or Snow(x, y, range, upTime, constTime, downTime, intensity) of a mission script.</summary>
    public void ScriptPrecipitation(bool snow, int x, int y, int range, int up, int hold, int down, int intensity) =>
        AddFront(snow ? WeatherKind.Snow : WeatherKind.Rain, x, y, range, up, hold, down, intensity, 0, NeutralOwner, 0);

    /// <summary>Storm(x, y, range, up, const, down, rainIntensity, stormIntensity, stormPower) of a mission script.</summary>
    public void ScriptStorm(int x, int y, int range, int up, int hold, int down, int rain, int storm, int power) =>
        AddStorm(x, y, range, up, hold, down, rain, storm, power, NeutralOwner, 0);

    /// <summary>Wind(upTime, constTime, downTime, intensity, alphaAngle) of a mission script.</summary>
    public void ScriptWind(int up, int hold, int down, int intensity, int angle) => AddWind(up, hold, down, intensity, angle);

    /// <summary>MeteorRain(x, y, range, upTime, constTime, downTime, intensity, power) of a mission script.</summary>
    public void ScriptMeteorRain(int x, int y, int range, int up, int hold, int down, int intensity, int power) =>
        AddFront(WeatherKind.MeteorRain, x, y, range, up, hold, down, intensity, power, NeutralOwner, 0);

    /// <summary>Meteor(x, y, power): one meteor on the cell (0x56EC80).</summary>
    public void ScriptMeteor(int x, int y, int power)
    {
        if (StrikeMissile(WeatherRules.Meteors, power) is { } stats && Nav.InBounds(x, y))
            DropMeteor(FixVec2.CellCenter(x, y), stats, 64, 64, NeutralOwner, 0);
    }

    /// <summary>Lighting(x, y, power): one lightning bolt on the cell (0x56EC00).</summary>
    public void ScriptLightning(int x, int y, int power)
    {
        if (StrikeMissile(WeatherRules.Lightning, power) is { } stats && Nav.InBounds(x, y))
            Lightning(FixVec2.CellCenter(x, y), stats, 0);
    }

    // ---------------------------------------------------------------- fronts

    private WeatherFrontState AddFront(WeatherKind kind, int x, int y, int range, int up, int hold, int down, int intensity, int power, int owner,
        int shooter, int group = 0)
    {
        var id = _nextFrontId++;
        var precipitation = kind is WeatherKind.Rain or WeatherKind.Snow;
        // The original's limits: range 4..127 cells for clouds (0x56E27C), times at least 1, intensity and power 1..10.
        var front = new WeatherFrontState
        {
            Id = id, Group = group != 0 ? group : id, Kind = kind, Owner = owner, ShooterId = shooter,
            X = precipitation ? x / CloudBlock * CloudBlock : x, Y = precipitation ? y / CloudBlock * CloudBlock : y,
            Range = precipitation ? System.Math.Clamp(range, 4, 127) : System.Math.Max(range, 1),
            Up = System.Math.Max(up, 1), Const = System.Math.Max(hold, 1), Down = System.Math.Max(down, 1),
            Intensity = System.Math.Clamp(intensity, 1, 10), Power = System.Math.Clamp(power, 1, 10),
            Rng = (uint)(Seed ^ ((ulong)id * 0x9E3779B97F4A7C15UL) ^ (ulong)Tick),
            NextEvent = 1,
        };
        if (kind == WeatherKind.MeteorRain)
        {
            // The shower's direction and steepness (0x56E7C4: random unless given; steepness 48..64).
            var rng = front.Rng;
            front.Angle = Rand(ref rng) & 255;
            front.Slant = Rand(ref rng) % 17 + 48;
            front.Rng = rng;
        }

        _fronts.Add(front);
        return front;
    }

    private void AddStorm(int x, int y, int range, int up, int hold, int down, int rain, int storm, int power, int owner, int shooter)
    {
        // A thunderstorm is a rain front and a storm front with one id (0x56E6A0).
        var rainFront = AddFront(WeatherKind.Rain, x, y, range, up, hold, down, rain, 0, owner, shooter);
        AddFront(WeatherKind.Storm, x, y, range, up, hold, down, storm, power, owner, shooter, rainFront.Group);
    }

    private void AddWind(int up, int hold, int down, int intensity, int angle)
    {
        var id = _nextFrontId++;
        _fronts.Add(new WeatherFrontState
        {
            Id = id, Group = id, Kind = WeatherKind.Wind, Up = System.Math.Max(up, 1), Const = System.Math.Max(hold, 1), Down = System.Math.Max(down, 1),
            Intensity = System.Math.Clamp(intensity, 1, 10), Angle = angle & 255, NextEvent = 1,
        });
    }

    /// <summary>Groups of rain, snow and storm fronts whose area holds the cell (0x56ED80).</summary>
    private List<int> CloudGroupsAt(int x, int y)
    {
        var groups = new List<int>();
        foreach (var front in _fronts)
        {
            if (front.Kind is WeatherKind.Wind or WeatherKind.MeteorRain || groups.Contains(front.Group))
                continue;
            long dx = x - front.X, dy = y - front.Y;
            if (dx * dx + dy * dy <= (long)front.Range * front.Range)
                groups.Add(front.Group);
        }

        return groups;
    }

    /// <summary>Clear sky: removes the clouds (and their storms) over the cell (0x56EA30).</summary>
    private void ClearSky(int x, int y)
    {
        var groups = CloudGroupsAt(x, y);
        _fronts.RemoveAll(f => groups.Contains(f.Group));
    }

    /// <summary>Per tick: the fronts' clocks, cloud drift, wind, strikes and meteors due (from UpdateSuperWeapons).</summary>
    private void UpdateWeather()
    {
        if (_fronts.Count == 0)
        {
            _windX = _windY = 0;
            if (_clouds != null)
                RebuildClouds();
            return;
        }

        long windX = 0, windY = 0;
        for (var i = 0; i < _fronts.Count; i++)
        {
            var front = _fronts[i];
            front.Elapsed++;
            if (front.Elapsed >= front.Duration)
            {
                _fronts.RemoveAt(i--);
                continue;
            }

            switch (front.Kind)
            {
                case WeatherKind.Rain or WeatherKind.Snow:
                    // The cloud follows the wind, updated every 40 (rain) or 60 (snow) ticks (0x56DEB8, 0x56DF53).
                    if (front.Elapsed >= front.NextEvent)
                    {
                        Drift(front);
                        front.NextEvent = front.Elapsed + (front.Kind == WeatherKind.Rain ? 40 : 60);
                    }

                    break;

                case WeatherKind.Storm or WeatherKind.MeteorRain when front.Elapsed >= front.NextEvent:
                {
                    var intensity = front.Current(front.Intensity);
                    var delay = 20;
                    if (intensity > 0)
                    {
                        var rng = front.Rng;
                        if (front.Kind == WeatherKind.Storm)
                            StormStrike(front, ref rng);
                        else
                            MeteorStrike(front, ref rng);
                        var d = (front.Kind == WeatherKind.Storm ? 400 : 500) / System.Math.Max(front.Range * intensity, 1);
                        delay = d > 1 ? Rand(ref rng) % d + d / 2 : 1;
                        front.Rng = rng;
                    }

                    front.NextEvent = front.Elapsed + System.Math.Max(delay, 1);
                    break;
                }

                case WeatherKind.Wind:
                {
                    var strength = front.Current(front.Intensity);
                    windX += (long)strength * Sin256(front.Angle) / 1024;
                    windY -= (long)strength * Cos256(front.Angle) / 1024;
                    break;
                }
            }
        }

        _windX = (int)windX;
        _windY = (int)windY;
        RebuildClouds();
    }

    /// <summary>Moves a cloud with the wind: whole blocks once the drift adds up to 1024 (0x56EE40).</summary>
    private void Drift(WeatherFrontState front)
    {
        var dt = front.Elapsed - front.LastDrift;
        front.LastDrift = front.Elapsed;
        front.DriftX += _windX * dt / 4;
        front.DriftY += _windY * dt / 4;
        while (front.DriftX >= 1024)
        {
            front.X += CloudBlock;
            front.DriftX -= 1024;
        }

        while (front.DriftX <= -1024)
        {
            front.X -= CloudBlock;
            front.DriftX += 1024;
        }

        while (front.DriftY >= 1024)
        {
            front.Y += CloudBlock;
            front.DriftY -= 1024;
        }

        while (front.DriftY <= -1024)
        {
            front.Y -= CloudBlock;
            front.DriftY += 1024;
        }
    }

    /// <summary>
    /// The cloud map from the rain and snow fronts now (every tick, so it follows from the fronts alone): each adds its
    /// current density (intensity × 255 / 10, ramped) over a disc of range / 4 blocks, 75 % on the ring before the edge
    /// and 50 % on the edge (0x56F1B0), capped at 255. The original adds and takes away the changes as they happen; the
    /// sum is the same.
    /// </summary>
    private void RebuildClouds()
    {
        _cloudsWidth = (Nav.Width + CloudBlock - 1) / CloudBlock;
        _cloudsHeight = (Nav.Height + CloudBlock - 1) / CloudBlock;
        if (_fronts.All(f => f.Kind is not (WeatherKind.Rain or WeatherKind.Snow)))
        {
            _clouds = null;
            return;
        }

        var size = _cloudsWidth * _cloudsHeight;
        if (_cloudSums?.Length != size)
            _cloudSums = new int[size];
        var map = _cloudSums;
        Array.Clear(map);
        foreach (var front in _fronts)
        {
            if (front.Kind is not (WeatherKind.Rain or WeatherKind.Snow))
                continue;
            var density = front.Current(front.Intensity * 255 / 10);
            if (density <= 0)
                continue;
            int cx = front.X / CloudBlock, cy = front.Y / CloudBlock, r = System.Math.Max(front.Range / CloudBlock, 1);
            for (var by = System.Math.Max(cy - r, 0); by <= System.Math.Min(cy + r, _cloudsHeight - 1); by++)
            {
                for (var bx = System.Math.Max(cx - r, 0); bx <= System.Math.Min(cx + r, _cloudsWidth - 1); bx++)
                {
                    int dx = System.Math.Abs(bx - cx), dy = System.Math.Abs(by - cy);
                    if (dx * dx + dy * dy > r * r)
                        continue;
                    var d = System.Math.Max(dx, dy) + System.Math.Min(dx, dy) / 2;
                    map[by * _cloudsWidth + bx] += d < r - 1 ? density : d == r - 1 ? density * 75 / 100 : density * 50 / 100;
                }
            }
        }

        if (_clouds?.Length != size)
            _clouds = new byte[size];
        for (var i = 0; i < map.Length; i++)
            _clouds[i] = (byte)System.Math.Min(map[i], 255);
    }

    /// <summary>Cloud density 0..255 over a cell (0 without clouds).</summary>
    public int CloudDensity(int x, int y)
    {
        if (_clouds == null)
            return 0;
        int bx = x / CloudBlock, by = y / CloudBlock;
        return (uint)bx < (uint)_cloudsWidth && (uint)by < (uint)_cloudsHeight ? _clouds[by * _cloudsWidth + bx] : 0;
    }

    /// <summary>Whether it snows over a cell (0x5683E0: a snow front exists and the cloud is dense enough).</summary>
    public bool IsSnowingAt(int x, int y) =>
        _clouds != null && CloudDensity(x, y) >= PrecipitationDensity && HasFront(WeatherKind.Snow);

    /// <summary>Whether it rains over a cell (0x568420). Every step of a ground unit asks (SimWorld.Cells), so it does not allocate.</summary>
    public bool IsRainingAt(int x, int y) =>
        _clouds != null && CloudDensity(x, y) >= PrecipitationDensity && HasFront(WeatherKind.Rain);

    private bool HasFront(WeatherKind kind)
    {
        foreach (var front in _fronts)
        {
            if (front.Kind == kind)
                return true;
        }

        return false;
    }

    /// <summary>
    /// Sight radius (cells) of a unit now (see <see cref="SightNow(Unit, int, bool)"/>), with the clock of this tick.
    /// </summary>
    public int SightNow(Unit unit, int radius) => SightNow(unit, radius, IsSightNight);

    /// <summary>
    /// Sight radius (cells) of a unit on the surface at night (<see cref="IsSightNight"/>) and in snow: each takes one
    /// sight level (4 cells) while it keeps at least one (Earth2150.exe 0x40ED90: the level drops by one at night, then by
    /// one in snow, each only while it is above 1; a unit underground is left alone, 0x414EC0). Buildings too: their
    /// update (0x424F10) runs the same pass. Levels count as radius / 4, so an aircraft's 2 extra cells (World.RulesAdapter) stay and are no level of
    /// their own, and a radius under 8 cells (one level) keeps all of it, also in snow.
    /// </summary>
    public int SightNow(Unit unit, int radius, bool night)
    {
        var spare = radius / Earth2150.Simulation.Vision.VisionGrid.CellsPerSightLevel - 1; // levels above the first
        if (spare <= 0 || unit.Layer != SurfaceLayer)
            return radius;
        var levels = night ? 1 : 0;
        if (_clouds != null)
        {
            var (x, y) = unit.Position.Cell;
            if (IsSnowingAt(x, y))
                levels++;
        }

        return radius - System.Math.Min(levels, spare) * Earth2150.Simulation.Vision.VisionGrid.CellsPerSightLevel;
    }

    /// <summary>
    /// Power of a solar building at <paramref name="daylight"/> percent (<see cref="SolarDaylight"/>), under the clouds 40 % +
    /// 60 % × (255 − density) / 255 of its output (0x423020): one division of power × cloud factor × daylight, as the original
    /// does (PAR.md "Clouds"), not one rounding per factor; other buildings unchanged.
    /// </summary>
    public int SolarPower(Unit building, int power, int daylight = 100)
    {
        if (building.Stats.Structure is not { Solar: true })
            return power;
        if (_clouds == null)
            return (int)((long)power * daylight / 100);
        var (x, y) = building.Position.Cell;
        var c = CloudDensity(x, y);
        return (int)((long)power * daylight * (40 * 255 + 60 * (255 - c)) / (100 * 100 * 255));
    }

    // ---------------------------------------------------------------- strikes

    /// <summary>The lightning or meteor missile for a strike of <paramref name="power"/> (1..10): index (count − 1) × power / 10.</summary>
    private static SuperMissileStats? StrikeMissile(IReadOnlyList<SuperMissileStats> missiles, int power) =>
        missiles.Count == 0 ? null : missiles[System.Math.Clamp((missiles.Count - 1) * System.Math.Clamp(power, 0, 10) / 10, 0, missiles.Count - 1)];

    /// <summary>A strike's power: the original's table of 20 values per front power (0x74947C), picked at random.</summary>
    private static int StrikePower(int frontPower, ref uint rng) => PowerTable[System.Math.Clamp(frontPower, 0, 10) * 20 + Rand(ref rng) % 20];

    /// <summary>A random point within the front's range (0x56F8D0: distance rand % (range + 1), direction rand &amp; 255).</summary>
    private (int X, int Y)? RandomPoint(WeatherFrontState front, ref uint rng)
    {
        var r = Rand(ref rng) % (front.Range + 1);
        var a = Rand(ref rng) & 255;
        var x = front.X + r * Sin256(a) / 1024;
        var y = front.Y - r * Cos256(a) / 1024;
        return Nav.InBounds(x, y) ? (x, y) : null;
    }

    private void StormStrike(WeatherFrontState front, ref uint rng)
    {
        if (RandomPoint(front, ref rng) is not { } point)
            return;
        // Lightning looks for the highest ground near the point: a square 4-6 cells wide on one draw in three, else 6-8 (0x570120).
        var reach = Rand(ref rng) % 3 == 0 ? Rand(ref rng) % 3 + 4 : Rand(ref rng) % 3 + 6;
        var best = point;
        var bestHeight = long.MinValue;
        if (Heights is { } heights)
        {
            for (var y = System.Math.Max(point.Y - reach, 0); y <= System.Math.Min(point.Y + reach, Nav.Height - 1); y++)
            {
                for (var x = System.Math.Max(point.X - reach, 0); x <= System.Math.Min(point.X + reach, Nav.Width - 1); x++)
                {
                    long h = heights[x, y];
                    if (h > bestHeight)
                    {
                        bestHeight = h;
                        best = (x, y);
                    }
                }
            }
        }

        if (StrikeMissile(WeatherRules.Lightning, StrikePower(front.Power, ref rng)) is { } stats)
            Lightning(FixVec2.CellCenter(best.X, best.Y), stats, front.ShooterId);
    }

    private void MeteorStrike(WeatherFrontState front, ref uint rng)
    {
        if (RandomPoint(front, ref rng) is not { } point)
            return;
        // The meteor comes from the shower's direction (± 4) at its steepness (− 4..0) (0x56FC5C).
        var direction = (front.Angle + Rand(ref rng) % 8 - 4) & 255;
        var slant = System.Math.Clamp(front.Slant + Rand(ref rng) % 4 - 4, 32, 64);
        if (StrikeMissile(WeatherRules.Meteors, StrikePower(front.Power, ref rng)) is { } stats)
            DropMeteor(FixVec2.CellCenter(point.X, point.Y), stats, direction, slant, front.Owner, front.ShooterId);
    }

    /// <summary>A lightning bolt at a point: a direct hit on what stands there.</summary>
    private void Lightning(FixVec2 at, SuperMissileStats stats, int shooterId)
    {
        _events.Add(new LightningStruck(Tick, at, SurfaceHeight(at), stats.Id));
        StrikeAt(at, stats, shooterId);
    }

    /// <summary>
    /// A meteor falling on a point from 16 cells above (0x56ED06), coming from <paramref name="direction"/> at
    /// <paramref name="slant"/> (64 straight down: 16 cells × cot of the slant away), at its speed.
    /// </summary>
    private void DropMeteor(FixVec2 at, SuperMissileStats stats, int direction, int slant, int owner, int shooterId)
    {
        // Horizontal offset of the start: 16 × cos(slant) / sin(slant) cells towards the direction it comes from.
        var sin = System.Math.Max(Sin256(slant), 1);
        var offsetFix = Fix.FromRatio(16 * Cos256(slant), sin);
        var from = new FixVec2(at.X + offsetFix * Fix.FromRatio(Sin256(direction), 1024), at.Y - offsetFix * Fix.FromRatio(Cos256(direction), 1024));
        from = new FixVec2(Fix.Clamp(from.X, Fix.Zero, Fix.FromInt(Nav.Width) - Fix.Half), Fix.Clamp(from.Y, Fix.Zero, Fix.FromInt(Nav.Height) - Fix.Half));
        var ground = SurfaceHeight(at);
        var top = Fix.Min(ground + Fix.FromInt(16), Fix.FromInt(31));
        var length = OctagonalDistance(at.X - from.X, at.Y - from.Y, top - ground);
        var speed = stats.Speed > Fix.Zero ? stats.Speed : Fix.FromInt(2);
        var missile = new SuperMissile
        {
            Id = _nextId++, Owner = owner, ShooterId = shooterId, Stats = stats, From = from, To = at, FromHeight = top, ToHeight = ground,
            Apex = Fix.Zero, Duration = System.Math.Max((length / speed).FloorToInt() + 1, 1),
        };
        _superMissiles.Add(missile);
        _events.Add(new SuperWeaponLaunched(Tick, shooterId, missile.Id, stats.Id, from, at));
    }

    /// <summary>The original's rand(): state × 214013 + 2531011, bits 16..30.</summary>
    private static int Rand(ref uint state)
    {
        state = state * 214013 + 2531011;
        return (int)((state >> 16) & 0x7FFF);
    }

    /// <summary>sin of a 256-step angle × 1024 (integer table, deterministic).</summary>
    internal static int Sin256(int angle)
    {
        angle &= 255;
        return angle switch
        {
            < 64 => QuarterSine[angle],
            < 128 => QuarterSine[128 - angle],
            < 192 => -QuarterSine[angle - 128],
            _ => -QuarterSine[256 - angle],
        };
    }

    internal static int Cos256(int angle) => Sin256(angle + 64);

    private static readonly int[] QuarterSine =
    [
        0, 25, 50, 75, 100, 125, 150, 175, 200, 224, 249, 273, 297, 321, 345, 369, 392, 415, 438, 460, 483, 505, 526, 548, 569, 590, 610,
        630, 650, 669, 688, 706, 724, 742, 759, 775, 792, 807, 822, 837, 851, 865, 878, 891, 903, 915, 926, 936, 946, 955, 964, 972, 980,
        987, 993, 999, 1004, 1009, 1013, 1016, 1019, 1021, 1023, 1024, 1024,
    ];

    /// <summary>The original's strike powers: 20 per front power 0..10 (Earth2150.exe 0x74947C).</summary>
    private static readonly int[] PowerTable =
    [
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 1,
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 2, 2,
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 2, 2, 3, 3,
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 2, 3, 3, 4, 4,
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 2, 2, 3, 3, 4, 5,
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 2, 2, 3, 3, 4, 5, 6,
        0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 2, 2, 3, 3, 4, 4, 5, 6, 7,
        0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 2, 2, 2, 3, 3, 4, 5, 6, 7, 8,
        0, 0, 0, 0, 0, 0, 1, 1, 1, 2, 2, 2, 3, 3, 4, 5, 6, 7, 8, 9,
        0, 0, 0, 0, 0, 0, 1, 1, 2, 2, 3, 3, 4, 4, 5, 6, 7, 8, 9, 10,
    ];

    private long WeatherHash()
    {
        long hash = 29;
        foreach (var front in _fronts)
        {
            hash = hash * 31 + front.Id;
            hash = hash * 31 + (int)front.Kind;
            hash = hash * 31 + front.X;
            hash = hash * 31 + front.Y;
            hash = hash * 31 + front.Elapsed;
            hash = hash * 31 + front.NextEvent;
            hash = hash * 31 + front.Rng;
        }

        return hash * 31 + _nextFrontId;
    }
}
