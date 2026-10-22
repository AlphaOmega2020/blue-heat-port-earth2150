using Godot;

namespace Earth2150.Menu;

/// <summary>
/// Camera of the menu battle (<see cref="MenuBattle"/>): a slow, smoothed drift between points of interest. Each shot
/// frames one subject for about 20-28 s while the camera sweeps slowly around it: a fight (where shots and kills were
/// recent), an army on the move (the largest group of one player's armed units, followed), a convoy (a harvester or
/// container transporter on its way, followed) or a base (the players in turn). A big fight cuts a quieter shot short.
/// Between subjects the camera glides (at most 14 cells per second). It stays on the far side of its subject as seen
/// from the map centre where it can, so it looks inward over the map, and within a few cells of the map, so the ground
/// at the bottom of the screen is never the void. The subject sits right of the screen centre (the menu covers the
/// left). Reads the world on the main thread only, once the battle runs.
/// </summary>
public sealed class MenuDirector
{
    private enum Kind { Fight, Army, Convoy, Base }

    /// <summary>How far the camera may go beyond the map edge (cells).</summary>
    private const float EdgeMargin = 4f;
    private const float MaxGlideSpeed = 14f;

    private readonly MenuBattle _battle;
    private readonly Func<float, float, float> _ground;
    private readonly Vector2 _map;
    private readonly Random _random;

    private Kind _kind = Kind.Base;
    private Vector2 _target;
    private List<int>? _units;
    private double _shotTime, _shotLength, _retarget;
    private float _shotAngle, _sweep;
    private int _baseTurn;
    private int _fightsInARow;
    private int _shots;

    private Vector2 _focus, _focusVelocity;
    private float _angle, _angleVelocity, _distance, _distanceVelocity, _lift, _liftVelocity, _y, _yVelocity, _lookY, _lookYVelocity;
    private bool _started;

    public MenuDirector(MenuBattle battle, Func<float, float, float> ground, Vector2 mapSize, int seed)
    {
        _battle = battle;
        _ground = ground;
        _map = mapSize;
        _random = new Random(seed);
        _baseTurn = _random.Next(8);
    }

    /// <summary>The current shot, for the log ("fight at (40, 82)").</summary>
    public string Shot => $"{_kind.ToString().ToLowerInvariant()} at ({_target.X:0}, {_target.Y:0})";

    /// <summary>The camera's bearing from its subject now, in degrees (diagnostics).</summary>
    public float Bearing => Mathf.RadToDeg(_angle);

    /// <summary>Number of shots so far (diagnostics).</summary>
    public int Shots => _shots;

    /// <summary>Diagnostics: a line per new shot (--menu-perf).</summary>
    public Action<string>? Log { get; set; }

    /// <summary>Moves <paramref name="camera"/> for this frame.</summary>
    public void Update(Camera3D camera, float delta)
    {
        var tick = _battle.World.Tick;
        if (!_started)
        {
            _started = true;
            Choose(tick, first: true);
            Snap();
        }
        else if (delta > 0f)
        {
            _shotTime += delta;
            _retarget -= delta;
            if (_retarget <= 0)
            {
                _retarget = 0.5;
                Retarget(tick);
            }

            if (_shotTime >= _shotLength || Cut(tick))
                Choose(tick, first: false);

            var (distance, lift) = Framing(_kind);
            _focus = SmoothDamp(_focus, _target, ref _focusVelocity, 2.6f, delta, MaxGlideSpeed);
            _angle = SmoothDampAngle(_angle, _shotAngle + _sweep * (float)_shotTime, ref _angleVelocity, 3.5f, delta);
            _distance = SmoothDamp(_distance, distance, ref _distanceVelocity, 3f, delta);
            _lift = SmoothDamp(_lift, lift, ref _liftVelocity, 3f, delta);
        }

        Compose(camera, delta);
    }

    private static (float Distance, float Lift) Framing(Kind kind) => kind switch
    {
        Kind.Fight => (29f, 15f),
        Kind.Army => (30f, 15f),
        Kind.Convoy => (24f, 12.5f),
        _ => (38f, 19f),
    };

    private void Snap()
    {
        _focus = _target;
        _angle = _shotAngle;
        (_distance, _lift) = Framing(_kind);
        _focusVelocity = Vector2.Zero;
        _angleVelocity = _distanceVelocity = _liftVelocity = 0f;
        _y = float.NaN;
        _lookY = float.NaN;
    }

    private void Compose(Camera3D camera, float delta)
    {
        var direction = new Vector2(Mathf.Cos(_angle), Mathf.Sin(_angle));
        var distance = Mathf.Max(Mathf.Min(_distance, InsideDistance(_focus, direction)), 12f);
        var position = _focus + direction * distance;
        var focusGround = _ground(_focus.X, _focus.Y);
        // Clear of the hills around the camera, and roughly the same view angle when the camera has to come closer.
        var around = _ground(position.X, position.Y);
        for (var i = 0; i < 6; i++)
        {
            var a = i * Mathf.Tau / 6;
            around = Mathf.Max(around, _ground(position.X + Mathf.Cos(a) * 5f, position.Y + Mathf.Sin(a) * 5f));
        }

        var wanted = Mathf.Max(focusGround + _lift * Mathf.Lerp(0.75f, 1f, distance / Mathf.Max(_distance, 1f)), around + 7f);
        _y = float.IsNaN(_y) || delta <= 0f ? wanted : SmoothDamp(_y, wanted, ref _yVelocity, 1.2f, delta);
        _y = Mathf.Max(_y, around + 4f);
        _lookY = float.IsNaN(_lookY) || delta <= 0f ? focusGround + 1f : SmoothDamp(_lookY, focusGround + 1f, ref _lookYVelocity, 1f, delta);

        camera.Position = new Vector3(position.X, _y, position.Y);
        var forward = new Vector3(_focus.X - position.X, 0f, _focus.Y - position.Y).Normalized();
        var right = forward.Cross(Vector3.Up);
        var look = new Vector3(_focus.X, _lookY, _focus.Y) - right * (distance * 0.22f);
        if (look.DistanceSquaredTo(camera.Position) > 0.01f)
            camera.LookAt(look, Vector3.Up);
    }

    /// <summary>How far from <paramref name="from"/> along <paramref name="direction"/> the camera stays near the map.</summary>
    private float InsideDistance(Vector2 from, Vector2 direction)
    {
        var limit = float.PositiveInfinity;
        if (direction.X > 1e-4f) limit = Mathf.Min(limit, (_map.X + EdgeMargin - from.X) / direction.X);
        if (direction.X < -1e-4f) limit = Mathf.Min(limit, (-EdgeMargin - from.X) / direction.X);
        if (direction.Y > 1e-4f) limit = Mathf.Min(limit, (_map.Y + EdgeMargin - from.Y) / direction.Y);
        if (direction.Y < -1e-4f) limit = Mathf.Min(limit, (-EdgeMargin - from.Y) / direction.Y);
        return Mathf.Max(limit, 0f);
    }

    // ------------------------------------------------------------------ shots

    /// <summary>
    /// The next subject: a fight first (but not a third one in a row), then (in a random order) an army, a convoy or the
    /// next player's base, each somewhere else than the last shot, so a long front line does not hold the camera. The
    /// same spot again only when there is nothing else.
    /// </summary>
    private void Choose(int tick, bool first)
    {
        Vector2? previous = first ? null : _target;
        _units = null;
        const float elsewhere = 20f;

        // After two fights in a row, something calmer first (a long war has fights everywhere, all the time).
        if (_fightsInARow < 2 && _battle.Fight(tick, away: previous, awayRadius: elsewhere) is { Heat: >= MenuBattle.FightHeat } fight)
        {
            _fightsInARow++;
            Begin(Kind.Fight, fight.Center, 22, 28);
            return;
        }

        _fightsInARow = 0;

        bool Army()
        {
            if (_battle.Army(away: previous, awayRadius: elsewhere) is not { } army || _battle.Track(army) is not { } at)
                return false;
            _units = army;
            Begin(Kind.Army, at, 20, 26);
            return true;
        }

        bool Convoy()
        {
            if (_battle.Convoy(_random, away: previous, awayRadius: elsewhere) is not { } convoy || _battle.Track([convoy]) is not { } at)
                return false;
            _units = [convoy];
            Begin(Kind.Convoy, at, 16, 20);
            return true;
        }

        bool Base(bool fresh)
        {
            var players = _battle.Players.ToList();
            for (var i = 0; i < players.Count; i++)
            {
                if (_battle.Base(players[_baseTurn++ % players.Count]) is { } at && (!fresh || previous is not { } p || at.DistanceTo(p) > elsewhere))
                {
                    Begin(Kind.Base, at, 20, 26);
                    return true;
                }
            }

            return false;
        }

        var roll = _random.NextDouble();
        Func<bool>[] order = roll < 0.4 ? [Army, () => Base(true), Convoy] : roll < 0.55 ? [Convoy, () => Base(true), Army] : [() => Base(true), Army, Convoy];
        if (order.Any(option => option()))
            return;
        if (_battle.Fight(tick, away: previous, awayRadius: elsewhere) is { Heat: >= MenuBattle.FightHeat } other)
        {
            Begin(Kind.Fight, other.Center, 22, 28);
            return;
        }

        if (_battle.Fight(tick) is { Heat: >= MenuBattle.FightHeat } same)
        {
            Begin(Kind.Fight, same.Center, 22, 28);
            return;
        }

        if (!Base(false))
            Begin(Kind.Base, _map / 2, 30, 30); // nothing left to show (everybody eliminated): the map centre, slowly
    }

    private void Begin(Kind kind, Vector2 target, double minSeconds, double maxSeconds)
    {
        _kind = kind;
        _target = target;
        _shotTime = 0;
        _retarget = 0.5;
        _shotLength = minSeconds + _random.NextDouble() * (maxSeconds - minSeconds);
        _sweep = Mathf.DegToRad(1.2f + 0.6f * (float)_random.NextDouble()) * (_random.Next(2) == 0 ? -1f : 1f);
        _shotAngle = ShotAngle(target);
        _shots++;
        Log?.Invoke($"MENU SHOT {_shots}: {Shot} for {_shotLength:0} s, bearing {Mathf.RadToDeg(_shotAngle):0} deg, sweep {Mathf.RadToDeg(_sweep):0.0} deg/s, camera at {_focus.X:0},{_focus.Y:0} bearing {Mathf.RadToDeg(_angle):0}");
    }

    /// <summary>
    /// The camera's bearing from the subject: away from the map centre (looking inward) where the camera fits there for
    /// the whole sweep, else the nearest bearing that fits.
    /// </summary>
    private float ShotAngle(Vector2 target)
    {
        var fromCentre = target - _map / 2;
        var outward = fromCentre.Length() > Mathf.Min(_map.X, _map.Y) * 0.12f ? Mathf.Atan2(fromCentre.Y, fromCentre.X) : _angle;
        outward += Mathf.DegToRad(-30f + 60f * (float)_random.NextDouble());
        var (distance, _) = Framing(_kind);
        var sweepEnd = _sweep * (float)_shotLength;
        var best = outward;
        var bestRoom = -1f;
        for (var step = 0; step <= 12; step++)
        {
            var candidate = outward + Mathf.DegToRad(15f * ((step + 1) / 2) * (step % 2 == 0 ? 1 : -1));
            var room = Mathf.Min(Room(target, candidate), Room(target, candidate + sweepEnd));
            if (room >= distance)
                return candidate;
            if (room > bestRoom)
            {
                bestRoom = room;
                best = candidate;
            }
        }

        return best;
    }

    private float Room(Vector2 target, float angle) => InsideDistance(target, new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)));

    private void Retarget(int tick)
    {
        switch (_kind)
        {
            case Kind.Fight:
                if (_battle.Fight(tick, _target, 24f) is { } fight && fight.Heat >= MenuBattle.FightHeat / 3)
                    _target = fight.Center;
                else if (_shotTime > 10)
                    _shotLength = Math.Min(_shotLength, _shotTime + 2); // the fight is over
                break;
            case Kind.Army or Kind.Convoy when _units != null:
                if (_battle.Track(_units, _kind == Kind.Army ? 2 : 1) is { } at)
                    _target = at;
                else
                    _shotLength = Math.Min(_shotLength, _shotTime + 2);
                break;
        }
    }

    /// <summary>A big fight elsewhere cuts a quieter shot short.</summary>
    private bool Cut(int tick) =>
        _kind != Kind.Fight && _shotTime > 8 && _battle.Fight(tick) is { } fight && fight.Heat >= 2 * MenuBattle.FightHeat;

    // ------------------------------------------------------------------ smoothing (critically damped, as in Unity's SmoothDamp)

    private static float SmoothDamp(float current, float target, ref float velocity, float smoothTime, float delta, float maxSpeed = float.PositiveInfinity)
    {
        smoothTime = Mathf.Max(0.0001f, smoothTime);
        var omega = 2f / smoothTime;
        var x = omega * delta;
        var exp = 1f / (1f + x + 0.48f * x * x + 0.235f * x * x * x);
        var maxChange = maxSpeed * smoothTime;
        var change = Mathf.Clamp(current - target, -maxChange, maxChange);
        var clampedTarget = current - change;
        var temp = (velocity + omega * change) * delta;
        velocity = (velocity - omega * temp) * exp;
        var output = clampedTarget + (change + temp) * exp;
        if (target - current > 0f == output > target)
        {
            output = target;
            velocity = 0f;
        }

        return output;
    }

    private static Vector2 SmoothDamp(Vector2 current, Vector2 target, ref Vector2 velocity, float smoothTime, float delta, float maxSpeed)
    {
        smoothTime = Mathf.Max(0.0001f, smoothTime);
        var omega = 2f / smoothTime;
        var x = omega * delta;
        var exp = 1f / (1f + x + 0.48f * x * x + 0.235f * x * x * x);
        var change = current - target;
        var maxChange = maxSpeed * smoothTime;
        if (change.LengthSquared() > maxChange * maxChange)
            change = change.Normalized() * maxChange;
        var clampedTarget = current - change;
        var temp = (velocity + omega * change) * delta;
        velocity = (velocity - omega * temp) * exp;
        var output = clampedTarget + (change + temp) * exp;
        if ((target - current).Dot(output - target) > 0f)
        {
            output = target;
            velocity = Vector2.Zero;
        }

        return output;
    }

    private static float SmoothDampAngle(float current, float target, ref float velocity, float smoothTime, float delta) =>
        SmoothDamp(current, current + Mathf.Wrap(target - current, -Mathf.Pi, Mathf.Pi), ref velocity, smoothTime, delta);
}
