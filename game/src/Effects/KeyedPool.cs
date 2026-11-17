using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;

namespace Earth2150.Effects;

/// <summary>
/// Free objects by key, for the combat pools (<see cref="EffectPool"/>, and the flashes, beams and projectile visuals of
/// the combat presenter): a stack per key, most recently returned first, with a cap on free objects per key, and counts
/// for diagnostics. A key's stack is made at its first return with room for the cap, so taking and returning allocate
/// nothing after that (a stack that grew while frames run would allocate at 5, 9, 17 and 33 free objects). Godot-free
/// (the tests link it).
/// </summary>
public sealed class KeyedPool<TKey, T>
    where TKey : notnull
    where T : class
{
    private readonly Dictionary<TKey, Stack<T>> _free;

    public KeyedPool(int capPerKey, IEqualityComparer<TKey>? comparer = null)
    {
        CapPerKey = capPerKey;
        _free = new Dictionary<TKey, Stack<T>>(comparer);
    }

    /// <summary>Most free objects kept per key; a return beyond it is refused (the caller frees the object).</summary>
    public int CapPerKey { get; }

    /// <summary>Objects built for the pool (<see cref="NoteBuilt"/>).</summary>
    public long Built { get; private set; }

    /// <summary>Objects taken from the free ones.</summary>
    public long Reused { get; private set; }

    /// <summary>Free objects over all keys.</summary>
    public int Idle { get; private set; }

    /// <summary>Takes a free object of <paramref name="key"/>, the most recently returned one first.</summary>
    public bool TryTake(TKey key, [MaybeNullWhen(false)] out T item)
    {
        if (_free.TryGetValue(key, out var stack) && stack.TryPop(out var free))
        {
            item = free;
            Idle--;
            Reused++;
            return true;
        }

        item = null;
        return false;
    }

    /// <summary>Keeps <paramref name="item"/> as free for <paramref name="key"/>; false when the key already has its cap.</summary>
    public bool Return(TKey key, T item)
    {
        if (!_free.TryGetValue(key, out var stack))
            _free[key] = stack = new Stack<T>(CapPerKey);
        if (stack.Count >= CapPerKey)
            return false;
        stack.Push(item);
        Idle++;
        return true;
    }

    /// <summary>Counts an object built for the pool (taken at once or returned later).</summary>
    public void NoteBuilt() => Built++;

    /// <summary>Free objects of <paramref name="key"/>.</summary>
    public int IdleOf(TKey key) => _free.TryGetValue(key, out var stack) ? stack.Count : 0;
}
