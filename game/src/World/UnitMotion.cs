using Earth2150.Core;
using Earth2150.Simulation.Units;
using Godot;

namespace Earth2150.World;

/// <summary>How a unit is presented moving over the map (from its chassis' PAR movement data).</summary>
public enum MovementKind
{
    /// <summary>Tracked and wheeled vehicles: pitch and roll with the terrain under them.</summary>
    Ground,
    /// <summary>UCS walkers (ObjectType flag 1 "Mech"): softer tilt, body bob from the walk animation.</summary>
    Walker,
    /// <summary>LC units and ED amphibians (flag 8 "Amphibia/hover"): float slightly above ground or water with a bob.</summary>
    Hover,
    /// <summary>Ships (flag 0x10 without ground movement): ride the water surface with a gentle swell.</summary>
    Naval,
    /// <summary>Aircraft (non-zero air movement delay): fly at altitude, bank into turns.</summary>
    Air,
    /// <summary>Buildings and towers: never move or tilt.</summary>
    Structure,
}

/// <summary>
/// Visual-only movement presentation of one unit, layered on top of the interpolated simulation position: aircraft
/// altitude and banking, hover bob, terrain-following pitch/roll for ground vehicles and walker body bob. All motion
/// is smoothed with frame-rate independent exponential filters; the simulation is never touched.
/// </summary>
public sealed class UnitMotion
{
    /// <summary>Cruise height of aircraft above the terrain (cells).</summary>
    public const float FlightAltitude = 1.8f;
    /// <summary>
    /// Height of one of the simulation's height bands (cells): band b flies b + 1 bands above the ground, so the lowest one is
    /// above it too and the cruising band 4 is at <see cref="FlightAltitude"/>.
    /// </summary>
    public const float BandHeight = FlightAltitude / (Earth2150.Simulation.SimWorld.CruiseBand + 1);
    /// <summary>
    /// How much lower than their simulated height (<see cref="Unit.AirHeight"/>) aircraft are drawn (cells): they cruise at
    /// <see cref="FlightAltitude"/> over level ground, the height they were drawn at before. Ranges and shots count them 1.05 cells lower
    /// there (SimWorld.HeightOf), until they count the simulated height too (issue #214).
    /// </summary>
    public const float FlightDrop = 0.7f;
    /// <summary>About the least height of a flying aircraft above the ground seen under it (cells; the bob comes on top): the simulated height follows a mean of the ground around, which a peak may stand out of.</summary>
    private const float LeastFlightHeight = 0.25f;
    /// <summary>Hover height of hover units above ground or water (cells).</summary>
    public const float HoverHeight = 0.1f;

    private static readonly Dictionary<string, MovementKind> Kinds = new(StringComparer.OrdinalIgnoreCase);

    private readonly Node3D _model;
    private readonly float _phase;
    private float _halfLength = -1, _halfWidth;
    private bool _started;
    private Vector2 _lastPosition;
    private float _lastYaw, _time;
    private float _pitch, _roll, _lift;
    // How far an aircraft hangs behind its height since its last landing phase: let go bit by bit, not at once.
    private float _airLag;

    public UnitMotion(Unit unit, Node3D model)
    {
        _model = model;
        Kind = KindOf(unit);
        _phase = (unit.Id * 2.399963f) % Mathf.Tau; // golden-angle spread so neighbours don't bob in step
    }

    public MovementKind Kind { get; }

    /// <summary>Smoothed visual ground speed (cells per second).</summary>
    public float Speed { get; private set; }

    /// <summary>Smoothed yaw rate (Godot radians per second; negative = turning right/clockwise).</summary>
    public float YawRate { get; private set; }

    /// <summary>Current height of the unit above the ground (aircraft altitude, hover height).</summary>
    public float Lift => _lift;

    /// <summary>Movement class of a unit from its blueprint's chassis ("CHASSIS # WEAPONS") or plain type id.</summary>
    public static MovementKind KindOf(Unit unit)
    {
        if (unit.IsStructure)
            return MovementKind.Structure;
        var chassis = unit.TypeId.Split('#')[0].Trim();
        if (Kinds.TryGetValue(chassis, out var kind))
            return kind;

        var movement = GameAssets.Files != null ? GameAssets.Rules.Find(chassis)?.Movement : null;
        kind = movement switch
        {
            null => MovementKind.Ground,
            { IsAircraft: true } => MovementKind.Air,
            _ when (movement.ObjectTypeFlags & 0x10) != 0 && movement.Soil == 0 && movement.Road == 0 => MovementKind.Naval,
            _ when (movement.ObjectTypeFlags & 8) != 0 => MovementKind.Hover,
            _ when (movement.ObjectTypeFlags & 1) != 0 => MovementKind.Walker,
            _ => MovementKind.Ground,
        };
        Kinds[chassis] = kind;
        return kind;
    }

    /// <summary>
    /// Forgets the motion so far: speed and yaw rate are 0, and the next <see cref="Update"/> takes the pose of the unit's
    /// current state at once, at any dt (a unit shown again or set down elsewhere keeps nothing of where it was).
    /// </summary>
    public void Restart()
    {
        _started = false;
        Speed = YawRate = 0;
    }

    /// <summary>
    /// Advances the presentation by <paramref name="dt"/> game seconds for the interpolated sim position
    /// <paramref name="position"/> (Godot X/Z) and yaw; at 0 (the world stands still) speed, tilt and bob hold.
    /// Returns the unit's world position and the model's local transform (tilt, bank and body offset) relative to the
    /// yawed unit node. <paramref name="airHeight"/> is an aircraft's interpolated simulated height in cells (null: an LC building
    /// transporter, which has none and is drawn by its band); its landing phases (<paramref name="landing"/>) take it from band to band
    /// at once, so the model follows them smoothly.
    /// </summary>
    public (Vector3 Position, Transform3D Model) Update(float dt, Vector2 position, float yaw, Func<float, float, float> height,
        Func<float, float, float>? water, Vector3 bodyOffset, int airBand = Earth2150.Simulation.SimWorld.CruiseBand, bool grounded = false,
        float? airHeight = null, bool landing = false)
    {
        var ground = height(position.X, position.Y);
        if (Kind == MovementKind.Structure)
            return (new Vector3(position.X, ground, position.Y), Transform3D.Identity);

        var snap = !_started;
        if (!_started)
        {
            _started = true;
            _lastPosition = position;
            _lastYaw = yaw;
        }

        if (dt > 0f)
        {
            _time += dt;
            var velocity = (position - _lastPosition) / dt;
            var yawRate = Mathf.AngleDifference(_lastYaw, yaw) / dt;
            Speed = Smooth(Speed, velocity.Length(), 10f, dt);
            YawRate = Smooth(YawRate, yawRate, 8f, dt);
        }

        _lastPosition = position;
        _lastYaw = yaw;

        float pitch = 0, roll = 0, lift = 0;
        var surface = ground;
        var floats = Kind is MovementKind.Hover or MovementKind.Naval;
        if (floats && water?.Invoke(position.X, position.Y) is { } level && level > surface)
            surface = level;

        switch (Kind)
        {
            case MovementKind.Ground:
                (pitch, roll) = TerrainTilt(position, yaw, height);
                break;

            case MovementKind.Walker:
                (pitch, roll) = TerrainTilt(position, yaw, height);
                pitch *= 0.6f;
                roll *= 0.6f;
                break;

            case MovementKind.Hover:
                (pitch, roll) = TerrainTilt(position, yaw, height);
                pitch *= 0.5f;
                roll = roll * 0.5f + Mathf.Clamp(-YawRate * Speed * 0.06f, -0.12f, 0.12f);
                lift = HoverHeight + 0.025f * Mathf.Sin(_time * 2.6f + _phase);
                break;

            case MovementKind.Naval:
                lift = 0.03f * Mathf.Sin(_time * 1.3f + _phase);
                roll = 0.035f * Mathf.Sin(_time * 0.9f + _phase * 1.7f);
                pitch = 0.02f * Mathf.Sin(_time * 1.1f + _phase * 0.6f);
                break;

            case MovementKind.Air when grounded:
                // Landed (SimWorld.Landing): on the ground, tilted with it; the lazy lift below lowers it from its last band.
                (pitch, roll) = TerrainTilt(position, yaw, height);
                break;

            case MovementKind.Air:
            {
                if (airHeight is { } flight)
                {
                    lift = Mathf.Max(flight - FlightDrop - ground, LeastFlightHeight);
                }
                else
                {
                    // Climb ahead of hills: the highest terrain under and slightly ahead of the aircraft.
                    var forward = new Vector2(Mathf.Cos(yaw), -Mathf.Sin(yaw));
                    var ahead = position + forward * Mathf.Clamp(Speed * 0.6f, 0f, 2.5f);
                    lift = Mathf.Max(ground, height(ahead.X, ahead.Y)) - ground + (airBand + 1) * BandHeight;
                }

                lift += 0.06f * Mathf.Sin(_time * 1.7f + _phase);
                // Bank into turns (right side down when turning right) and lean the nose into forward flight.
                roll = Mathf.Clamp(-YawRate * (0.08f + Speed * 0.12f), -0.4f, 0.4f) + 0.02f * Mathf.Sin(_time * 1.1f + _phase);
                pitch = -Mathf.Clamp(Speed * 0.06f, 0f, 0.2f);
                break;
            }
        }

        if (snap)
        {
            _pitch = pitch;
            _roll = roll;
            _lift = lift;
            _airLag = 0f;
        }
        else
        {
            var tiltRate = Kind == MovementKind.Air ? 3f : 9f;
            _pitch = Smooth(_pitch, pitch, tiltRate, dt);
            _roll = Smooth(_roll, roll, tiltRate, dt);
            if (Kind != MovementKind.Air)
            {
                _lift = Smooth(_lift, lift, 12f, dt); // floating units track their bob closely
            }
            else if (airHeight == null || landing || grounded)
            {
                // Lazily from band to band and to the ground (LC building transporters over the terrain).
                _lift = Smooth(_lift, lift, 2.5f, dt);
                _airLag = _lift - lift;
            }
            else
            {
                _airLag = Smooth(_airLag, 0f, 2.5f, dt);
                _lift = lift + _airLag; // in flight on its simulated height, which moves evenly already
            }
        }

        // Pitch turns about the model's lateral axis (+Z, positive = nose up), roll about its forward axis (+X,
        // positive = right side down); the walker body offset stays vertical in the tilted body frame.
        var basis = new Basis(Vector3.Back, _pitch) * new Basis(Vector3.Right, _roll);
        var baseHeight = floats ? surface : ground;
        // Moving over water: a wake for the modern water (WaterWakes; does nothing with the default water).
        if (floats && surface > ground + 0.02f && Speed > 0.15f)
            WaterWakes.Report(position, yaw, Speed);
        return (new Vector3(position.X, baseHeight + _lift, position.Y), new Transform3D(basis, basis * bodyOffset));
    }

    /// <summary>Pitch and roll of the ground under the unit, from heights in front, behind, left and right of it.</summary>
    private (float Pitch, float Roll) TerrainTilt(Vector2 position, float yaw, Func<float, float, float> height)
    {
        if (_halfLength < 0)
            MeasureFootprint();

        // Godot yaw turns +X (the model's forward) to (cos, -sin) and +Z (its right side) to (sin, cos) on the map.
        var forward = new Vector2(Mathf.Cos(yaw), -Mathf.Sin(yaw)) * _halfLength;
        var right = new Vector2(Mathf.Sin(yaw), Mathf.Cos(yaw)) * _halfWidth;
        float front = height(position.X + forward.X, position.Y + forward.Y), back = height(position.X - forward.X, position.Y - forward.Y);
        float rightSide = height(position.X + right.X, position.Y + right.Y), leftSide = height(position.X - right.X, position.Y - right.Y);
        var pitch = Mathf.Atan2(front - back, 2 * _halfLength);
        var roll = Mathf.Atan2(leftSide - rightSide, 2 * _halfWidth);
        return (Mathf.Clamp(pitch, -0.6f, 0.6f), Mathf.Clamp(roll, -0.6f, 0.6f));
    }

    /// <summary>Sampling distances from the model's horizontal extent (most of its half length and half width).</summary>
    private void MeasureFootprint()
    {
        Aabb? bounds = null;
        foreach (var node in _model.FindChildren("*", nameof(MeshInstance3D), recursive: true, owned: false))
        {
            if (node is not MeshInstance3D { Mesh: not null } mesh)
                continue;
            var box = _model.GlobalTransform.AffineInverse() * mesh.GlobalTransform * mesh.Mesh.GetAabb();
            bounds = bounds is { } b ? b.Merge(box) : box;
        }

        var size = bounds?.Size ?? new Vector3(0.8f, 0, 0.6f);
        _halfLength = Mathf.Clamp(size.X * 0.4f, 0.2f, 0.8f);
        _halfWidth = Mathf.Clamp(size.Z * 0.4f, 0.2f, 0.8f);
    }

    /// <summary>Exponential approach towards <paramref name="target"/> at <paramref name="rate"/> per second (frame-rate independent).</summary>
    private static float Smooth(float value, float target, float rate, float dt) =>
        Mathf.Lerp(value, target, 1f - Mathf.Exp(-rate * dt));
}
