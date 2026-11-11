using Earth2150.Effects;
using Xunit;

namespace Earth2150.Rendering.Tests;

/// <summary>The free-object bookkeeping of the combat pools (game/src/Effects/KeyedPool.cs).</summary>
public class KeyedPoolTests
{
    private sealed class Item(string name)
    {
        public string Name { get; } = name;
    }

    [Fact]
    public void An_empty_key_gives_nothing()
    {
        var pool = new KeyedPool<string, Item>(4);
        Assert.False(pool.TryTake("PYEXP_FS_G", out var item));
        Assert.Null(item);
        Assert.Equal(0, pool.Reused);
        Assert.Equal(0, pool.Idle);
    }

    [Fact]
    public void Returned_objects_come_back_most_recent_first_and_only_for_their_key()
    {
        var pool = new KeyedPool<string, Item>(4);
        var a = new Item("a");
        var b = new Item("b");
        Assert.True(pool.Return("shot", a));
        Assert.True(pool.Return("shot", b));
        Assert.False(pool.TryTake("kill", out _));
        Assert.True(pool.TryTake("shot", out var first));
        Assert.True(pool.TryTake("shot", out var second));
        Assert.Same(b, first);
        Assert.Same(a, second);
        Assert.False(pool.TryTake("shot", out _));
        Assert.Equal(2, pool.Reused);
        Assert.Equal(0, pool.Idle);
    }

    [Fact]
    public void A_return_beyond_the_cap_is_refused()
    {
        var pool = new KeyedPool<string, Item>(2);
        Assert.True(pool.Return("shot", new Item("1")));
        Assert.True(pool.Return("shot", new Item("2")));
        Assert.False(pool.Return("shot", new Item("3")));
        Assert.True(pool.Return("kill", new Item("4"))); // the cap is per key
        Assert.Equal(2, pool.IdleOf("shot"));
        Assert.Equal(1, pool.IdleOf("kill"));
        Assert.Equal(3, pool.Idle);
    }

    [Fact]
    public void Keys_follow_the_comparer()
    {
        var pool = new KeyedPool<string, Item>(4, StringComparer.OrdinalIgnoreCase);
        var item = new Item("x");
        pool.Return("pyexp_fs_g", item);
        Assert.True(pool.TryTake("PYEXP_FS_G", out var taken));
        Assert.Same(item, taken);
    }

    [Fact]
    public void Built_counts_only_what_the_caller_notes()
    {
        var pool = new KeyedPool<string, Item>(4);
        pool.NoteBuilt();
        pool.NoteBuilt();
        pool.Return("shot", new Item("x"));
        Assert.Equal(2, pool.Built);
        Assert.Equal(0, pool.Reused);
    }
}
