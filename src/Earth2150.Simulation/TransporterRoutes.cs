namespace Earth2150.Simulation;

/// <summary>The player's transporter between two worlds (the original's state 0): it lands when it is due and the destination has a landing zone.</summary>
public sealed class TransporterTransit
{
    public int Owner { get; init; }
    public int Source { get; init; }
    public int Destination { get; init; }
    /// <summary>Clock ticks when it left and when it is due at the destination.</summary>
    public int Departed { get; init; }
    public int Arrives { get; init; }
    /// <summary>The transporter itself (its hit points; null: a new one), the units and the credits on board.</summary>
    public EntitySnapshot? Craft { get; init; }
    public required IReadOnlyList<TransporterCargo> Cargo { get; init; }
    public int Credits { get; init; }
}

/// <summary>
/// The original model of the two-world campaign across the worlds of one game (<see cref="TransportMode.Original"/>,
/// docs/ROADMAP.md "Two-world campaign"): each of <see cref="Players"/> has one transporter. Run once per clock tick after
/// every world stepped (<see cref="Tick"/>):
/// <list type="number">
/// <item>a transporter that left a world (<see cref="SimWorld.TakeTransporterDepartures"/>) flies for the flight time;</item>
/// <item>"Transporter rufen" in a world (<see cref="SimWorld.TakeTransporterCalls"/>) orders the transporter in another
/// world there (one between the worlds cannot be called, as in the original);</item>
/// <item>a transporter due at its destination comes down over the active landing zone there, with everything on board;
/// without one there it waits in the air until there is one (as the original did);</item>
/// <item>a player without a transporter (none yet, or shot down) gets a new one over the first active landing zone, the
/// mission area's before the bases' [port; the original makes one only at the player's own base, 0x4CBAE0 and 0x4709E0:
/// issue #127].</item>
/// </list>
/// Deterministic; <see cref="Hash"/> covers the flights (each world's state hash covers its own transporter).
/// </summary>
public sealed class TransporterRoutes
{
    private readonly List<(int Number, SimWorld World)> _worlds;
    private readonly int[] _players;
    private readonly Func<int, int, int> _flightTicks;
    private readonly List<TransporterTransit> _transit = [];

    /// <param name="worlds">The worlds by script number (0 the mission area, 1-3 the bases).</param>
    /// <param name="players">Players with a transporter (the campaign's player).</param>
    /// <param name="flightTicks">Ticks of a flight from one world to another.</param>
    public TransporterRoutes(IEnumerable<(int Number, SimWorld World)> worlds, IEnumerable<int> players, Func<int, int, int> flightTicks)
    {
        _worlds = worlds.OrderBy(w => w.Number).ToList();
        _players = players.Distinct().Order().ToArray();
        _flightTicks = flightTicks;
        foreach (var (number, world) in _worlds)
        {
            world.TransportMode = TransportMode.Original;
            world.WorldNumber = number;
        }
    }

    public IReadOnlyList<int> Players => _players;

    /// <summary>Transporters between the worlds, oldest first.</summary>
    public IReadOnlyList<TransporterTransit> InTransit => _transit;

    public SimWorld? World(int number) => _worlds.FirstOrDefault(w => w.Number == number).World;

    /// <summary>The world a player's transporter is in and its state there; null while it flies or when there is none.</summary>
    public (int World, TransporterState State)? Locate(int player)
    {
        foreach (var (number, world) in _worlds)
        {
            if (world.TransporterOf(player) is { } state)
                return (number, state);
        }

        return null;
    }

    /// <summary>A player's transporter between the worlds, or null.</summary>
    public TransporterTransit? TransitOf(int player) => _transit.FirstOrDefault(t => t.Owner == player);

    /// <summary>Puts a transporter in the air (one carried from an earlier game that had nowhere to land); it lands as usual.</summary>
    public void Hold(TransporterTransit transit) => _transit.Add(transit);

    /// <summary>The routes' part of a clock tick (see the class summary); <paramref name="now"/> is the clock's tick.</summary>
    public void Tick(int now)
    {
        foreach (var (number, world) in _worlds)
        {
            foreach (var departure in world.TakeTransporterDepartures())
            {
                _transit.Add(new TransporterTransit
                {
                    Owner = departure.Owner, Source = number, Destination = departure.Destination, Departed = now,
                    Arrives = now + System.Math.Max(_flightTicks(number, departure.Destination), 1), Craft = departure.Craft, Cargo = departure.Cargo,
                    Credits = departure.Credits,
                });
            }
        }

        foreach (var (number, world) in _worlds)
        {
            foreach (var (owner, _) in world.TakeTransporterCalls())
            {
                if (Locate(owner) is { } at && at.World != number)
                    World(at.World)!.OrderTransporter(owner, number);
            }
        }

        for (var i = 0; i < _transit.Count; i++)
        {
            var flight = _transit[i];
            if (now < flight.Arrives || World(flight.Destination) is not { } destination ||
                !destination.ReceiveTransporter(flight.Owner, flight.Craft, flight.Cargo, flight.Credits, flight.Source))
                continue;
            _transit.RemoveAt(i--);
        }

        foreach (var player in _players)
        {
            if (Locate(player) != null || TransitOf(player) != null)
                continue;
            foreach (var (_, world) in _worlds)
            {
                if (world.CreateTransporter(player) != null)
                    break;
            }
        }
    }

    /// <summary>A copy of a player's transporter, wherever it is, with what is on board: the campaign's base carries it. Changes nothing.</summary>
    public (EntitySnapshot? Craft, IReadOnlyList<TransporterCargo> Cargo, int Credits)? Carry(int player)
    {
        // A craft destroyed in this tick (a script's KillArea) is still findable until the next step: it is lost with everything
        // on board, as that step finds (SimWorld.UpdateTransporters).
        if (Locate(player) is { } at && World(at.World) is { } world && world.Find(at.State.UnitId) is { IsAlive: true } craft)
            return (SimWorld.CaptureEntity(craft), at.State.Cargo.ToList(), at.State.Credits);
        if (TransitOf(player) is { } flight)
            return (flight.Craft, flight.Cargo.ToList(), flight.Credits);

        // One that left a world in this tick has no flight yet (Tick makes it one).
        foreach (var (_, source) in _worlds)
        {
            foreach (var departure in source.PendingTransporterDepartures)
            {
                if (departure.Owner == player)
                    return (departure.Craft, departure.Cargo.ToList(), departure.Credits);
            }
        }

        return null;
    }

    /// <summary>The flights' state for the clock world's hash.</summary>
    public long Hash()
    {
        long hash = 104729 + _transit.Count;
        foreach (var t in _transit)
        {
            hash = hash * 31 + t.Owner;
            hash = hash * 31 + t.Source * 7 + t.Destination;
            hash = hash * 31 + t.Departed;
            hash = hash * 31 + t.Arrives;
            hash = hash * 31 + (t.Craft?.Hp ?? -1);
            hash = hash * 31 + t.Credits;
            foreach (var cargo in t.Cargo)
                hash = hash * 31 + cargo.World * 7919 + cargo.Id;
        }

        return hash;
    }
}
