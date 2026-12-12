using Earth2150.UI;
using Godot;
using Xunit;

namespace Earth2150.Controls.Tests;

/// <summary>The message history behind the HUD's "Nachrichten und Meldungen": order, capacity, unread count, save format.</summary>
public class MessageHistoryTests
{
    private static HistoryEntry Note(string line, long ticks = 0) => new(HistoryKind.Note, ticks, line);

    [Fact]
    public void Newest_comes_first()
    {
        var history = new MessageHistory();
        history.Add(Note("first", 10));
        history.Add(Note("second", 20));
        history.Add(Note("third", 30));
        Assert.Equal(["third", "second", "first"], history.NewestFirst.Select(e => e.Line));
        Assert.Equal("third", history.Newest?.Line);
        // Numbered in the order they came.
        Assert.True(history.NewestFirst[0].Id > history.NewestFirst[1].Id);
    }

    [Fact]
    public void Keeps_the_last_fifty()
    {
        var history = new MessageHistory();
        Assert.Equal(50, history.Capacity);
        for (var i = 1; i <= 120; i++)
            history.Add(Note($"line {i}", i));
        Assert.Equal(50, history.Count);
        Assert.Equal("line 120", history.NewestFirst[0].Line);
        Assert.Equal("line 71", history.NewestFirst[^1].Line);
        // At most as many unread as there are entries.
        Assert.Equal(50, history.Unread);
    }

    [Fact]
    public void Unread_counts_since_the_last_look()
    {
        var history = new MessageHistory();
        history.Add(Note("a"));
        history.Add(Note("b"));
        Assert.Equal(2, history.Unread);
        var version = history.Version;
        history.MarkRead();
        Assert.Equal(0, history.Unread);
        Assert.True(history.Version > version);
        history.Add(Note("c"));
        Assert.Equal(1, history.Unread);
        history.Clear();
        Assert.Equal(0, history.Count);
        Assert.Equal(0, history.Unread);
    }

    [Fact]
    public void Save_format_round_trips()
    {
        var history = new MessageHistory();
        history.Add(new HistoryEntry(HistoryKind.Message, 600, "Basis: Lage", HistoryWorld.Base, "Hauptquartier", "Basis: Lage\n\nZweiter \"Absatz\" … ä ö ü"));
        history.Add(new HistoryEntry(HistoryKind.Alert, 1234, "Einheit verloren: Panzer", HistoryWorld.Mission, At: new Vector3(12.5f, 3.25f, 80.125f), Tone: HistoryTone.Bad));
        history.Add(new HistoryEntry(HistoryKind.Console, -1, "Artefakt gefunden.", Tone: HistoryTone.Credits));
        var json = history.ToJson();

        var loaded = new MessageHistory();
        loaded.Add(Note("replayed during the load"));
        Assert.True(loaded.Restore(json));
        Assert.Equal(0, loaded.Unread);
        var expected = history.NewestFirst;
        var actual = loaded.NewestFirst;
        Assert.Equal(expected.Count, actual.Count);
        for (var i = 0; i < expected.Count; i++)
            Assert.Equal(expected[i] with { Id = 0 }, actual[i] with { Id = 0 });
        Assert.True(actual[2].HasText);
        Assert.False(actual[2].HasLocation);
        Assert.True(actual[1].HasLocation);
        Assert.Equal(new Vector3(12.5f, 3.25f, 80.125f), actual[1].At);
    }

    [Fact]
    public void Unreadable_saves_leave_the_history_alone()
    {
        var history = new MessageHistory();
        history.Add(Note("kept"));
        Assert.False(history.Restore(null));
        Assert.False(history.Restore("not json"));
        Assert.False(history.Restore("{\"kind\":\"note\"}"));
        Assert.Equal("kept", Assert.Single(history.NewestFirst).Line);

        // Entries it cannot read are skipped; a longer list keeps its newest.
        var items = string.Join(",", Enumerable.Range(1, 60).Select(i => $"{{\"kind\":\"alert\",\"ticks\":{i},\"line\":\"l{i}\"}}"));
        Assert.True(history.Restore($"[{{\"kind\":\"bogus\",\"line\":\"x\"}},{{\"kind\":\"note\"}},{items}]"));
        Assert.Equal(50, history.Count);
        Assert.Equal("l60", history.NewestFirst[0].Line);
        Assert.Equal("l11", history.NewestFirst[^1].Line);
    }

    [Fact]
    public void Entries_with_an_escaped_lone_surrogate_are_skipped()
    {
        // System.Text.Json reports a lone surrogate escaped in a string or a property name with InvalidOperationException:
        // only that entry is lost.
        var history = new MessageHistory();
        history.Add(Note("replaced"));
        Assert.True(history.Restore("[{\"kind\":\"note\",\"line\":\"\\ud800\"},{\"kind\":\"note\",\"line\":\"good\"}," +
                                    "{\"kind\":\"note\",\"line\":\"x\",\"\\ud800\":1}]"));
        Assert.Equal("good", Assert.Single(history.NewestFirst).Line);
    }

    [Fact]
    public void Text_that_is_no_valid_utf16_leaves_the_history_alone()
    {
        // Raw in the text itself, a lone surrogate fails JsonDocument.Parse with ArgumentException.
        var history = new MessageHistory();
        history.Add(Note("kept"));
        Assert.False(history.Restore("[{\"kind\":\"note\",\"line\":\"\ud800\"}]"));
        Assert.Equal("kept", Assert.Single(history.NewestFirst).Line);
    }

    [Fact]
    public void Fields_of_the_wrong_type_are_ignored()
    {
        var history = new MessageHistory();
        Assert.True(history.Restore("[{\"kind\":\"note\",\"line\":\"x\",\"ticks\":\"600\"},{\"kind\":\"note\",\"line\":\"y\",\"ticks\":null}," +
                                    "{\"kind\":\"note\",\"line\":\"z\",\"at\":[\"1\",2,3]}]"));
        Assert.Equal(3, history.Count);
        Assert.All(history.NewestFirst, e => Assert.Equal(-1, e.GameTicks));
        Assert.All(history.NewestFirst, e => Assert.False(e.HasLocation));
    }

    [Fact]
    public void Coordinates_outside_the_float_range_are_ignored()
    {
        // (float)1e39 is an infinity, which ToJson cannot write: it would make every later save fail.
        var history = new MessageHistory();
        Assert.True(history.Restore("[{\"kind\":\"alert\",\"line\":\"x\",\"at\":[1e39,0,0]}]"));
        var entry = Assert.Single(history.NewestFirst);
        Assert.False(entry.HasLocation);
        Assert.True(new MessageHistory().Restore(history.ToJson()));
    }

    [Fact]
    public void A_message_has_more_to_read_than_its_line()
    {
        Assert.False(new HistoryEntry(HistoryKind.Message, 0, "Kurz", Text: "Kurz").HasText);
        Assert.False(new HistoryEntry(HistoryKind.Message, 0, "Kurz", Text: "  ").HasText);
        Assert.True(new HistoryEntry(HistoryKind.Message, 0, "Betreff", Text: "Betreff\n\nText").HasText);
    }
}
