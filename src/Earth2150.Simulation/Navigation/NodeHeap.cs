namespace Earth2150.Simulation.Navigation;

/// <summary>
/// 4-ary min-heap of search nodes keyed by (f, insertion order) packed into one long, reused across searches (no
/// allocation per search). Keys are unique, so the pop order is fully determined by the keys: any correct priority
/// queue pops the same sequence (the pathfinders' tie-break by insertion order is unchanged).
/// </summary>
internal sealed class NodeHeap
{
    private long[] _keys = new long[1024];
    private int[] _values = new int[1024];
    private int _count;

    public int Count => _count;

    public void Clear() => _count = 0;

    /// <summary>Key for priority <paramref name="f"/> (non-negative) and insertion <paramref name="order"/> (below 2^32).</summary>
    public static long Key(int f, long order) => ((long)f << 32) | (uint)order;

    public void Push(int value, long key)
    {
        if (_count == _keys.Length)
        {
            Array.Resize(ref _keys, _count * 2);
            Array.Resize(ref _values, _count * 2);
        }

        var keys = _keys;
        var values = _values;
        var i = _count++;
        while (i > 0)
        {
            var parent = (i - 1) >> 2;
            var parentKey = keys[parent];
            if (parentKey <= key)
                break;
            keys[i] = parentKey;
            values[i] = values[parent];
            i = parent;
        }

        keys[i] = key;
        values[i] = value;
    }

    public bool TryPop(out int value)
    {
        if (_count == 0)
        {
            value = 0;
            return false;
        }

        var keys = _keys;
        var values = _values;
        value = values[0];
        var last = --_count;
        if (last == 0)
            return true;
        var key = keys[last];
        var item = values[last];
        var i = 0;
        while (true)
        {
            // 4-ary heap: shallower than a binary heap, and the children share a cache line.
            var first = (i << 2) + 1;
            if (first >= last)
                break;
            var child = first;
            var childKey = keys[first];
            var end = System.Math.Min(first + 4, last);
            for (var c = first + 1; c < end; c++)
            {
                if (keys[c] < childKey)
                {
                    child = c;
                    childKey = keys[c];
                }
            }

            if (childKey >= key)
                break;
            keys[i] = childKey;
            values[i] = values[child];
            i = child;
        }

        keys[i] = key;
        values[i] = item;
        return true;
    }
}
