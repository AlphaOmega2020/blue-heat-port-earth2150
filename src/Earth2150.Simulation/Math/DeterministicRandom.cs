namespace Earth2150.Simulation.Math;

/// <summary>xorshift64* PRNG. Part of the world state, so it is saved, hashed and identical on every peer.</summary>
public sealed class DeterministicRandom(ulong seed)
{
    private ulong _state = seed == 0 ? 0x9E3779B97F4A7C15UL : seed;

    public ulong State => _state;

    /// <summary>Continues from a saved <see cref="State"/> (a world carried in a snapshot).</summary>
    internal void Restore(ulong state) => _state = state == 0 ? 0x9E3779B97F4A7C15UL : state;

    public ulong NextULong()
    {
        _state ^= _state >> 12;
        _state ^= _state << 25;
        _state ^= _state >> 27;
        return _state * 0x2545F4914F6CDD1DUL;
    }

    /// <summary>Uniform integer in [0, maxExclusive).</summary>
    public int Next(int maxExclusive) => (int)(NextULong() % (ulong)maxExclusive);
}
