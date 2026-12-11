using Earth2150.Audio;
using Xunit;

namespace Earth2150.Controls.Tests;

/// <summary>What the player has seen, as a save keeps it (<see cref="SightingMemory"/>).</summary>
public class SightingMemoryTests
{
    private static SightingMemory Sample() => new() { Units = { [7] = 1200, [3] = 1000, [12] = 40 }, MainBases = { 2, 1 }, Artefacts = { 5 } };

    [Fact]
    public void Comes_back_from_json()
    {
        var restored = new SightingMemory { Units = { [99] = 1 }, MainBases = { 9 }, Artefacts = { 9 } };
        Assert.True(restored.Restore(Sample().ToJson(0), 1200));
        Assert.Equal(Sample().Units, restored.Units);
        Assert.Equal(Sample().MainBases, restored.MainBases);
        Assert.Equal(Sample().Artefacts, restored.Artefacts);
    }

    [Fact]
    public void Leaves_out_units_seen_too_long_ago()
    {
        var restored = new SightingMemory();
        Assert.True(restored.Restore(Sample().ToJson(1000), 1200));
        Assert.Equal([3, 7], restored.Units.Keys.Order());
        Assert.Equal([1, 2], restored.MainBases.Order());
    }

    [Fact]
    public void Leaves_out_units_seen_at_no_possible_tick()
    {
        var restored = new SightingMemory();
        Assert.True(restored.Restore(Sample().ToJson(0), 1199));
        Assert.Equal([3, 12], restored.Units.Keys.Order());
        Assert.True(restored.Restore("""{"units":[3,-2147483648,4,0],"bases":[],"artefacts":[]}""", 1199));
        Assert.Equal([4], restored.Units.Keys);
    }

    [Fact]
    public void An_empty_memory_comes_back_empty()
    {
        var restored = Sample();
        Assert.True(restored.Restore(new SightingMemory().ToJson(0), 1200));
        Assert.Empty(restored.Units);
        Assert.Empty(restored.MainBases);
        Assert.Empty(restored.Artefacts);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("{")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("""{"\ud800":1}""")]
    [InlineData("""{"units":[1],"bases":[],"artefacts":[]}""")]
    [InlineData("""{"units":[],"bases":["x"],"artefacts":[]}""")]
    public void Keeps_what_it_has_when_there_is_nothing_to_read(string? json)
    {
        var memory = Sample();
        Assert.False(memory.Restore(json, 1200));
        Assert.Equal(Sample().ToJson(0), memory.ToJson(0));
    }
}
