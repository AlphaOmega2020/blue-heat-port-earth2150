using Earth2150.Audio;
using Earth2150.Formats.Audio;
using Earth2150.Persistence;
using Earth2150.World;
using Godot;
using Xunit;

namespace Earth2150.Controls.Tests;

/// <summary>
/// The original's game-flow features the port took over: the default keys of pause, game speed, follow camera, the camera
/// to the selection, "select all visible" and control group 10; the speed steps and limits (gamerate 20, ±5 within
/// 5..50); the pause reasons; the autosave's rotating slots; and the in-game music rule (day, night, war) with the
/// faction's music pack.
/// </summary>
public class GameClockTests
{
    private static KeyBindingMap NewMap() => new(KeyActions.All);

    [Fact]
    public void Default_keys_follow_the_original_where_they_are_free()
    {
        var map = NewMap();
        // The original's own keys (Earth2150.exe's default key table at 0x742454): NumLock, Num *, Num 0, 0, - and Ä.
        Assert.Equal([Key.Numlock, Key.Pause], map.Chords(KeyActions.Pause).Select(c => c.Key));
        Assert.Equal(Key.KpMultiply, map.Primary(KeyActions.SpeedDefault).Key);
        Assert.Equal(Key.Kp0, map.Primary(KeyActions.CameraToSelection).Key);
        Assert.Equal(Key.Key0, map.Primary(KeyActions.Group(10)).Key);
        Assert.Equal(Key.Slash, map.Primary(KeyActions.SelectGroundVisible).Key); // "-" on a German keyboard
        Assert.Equal(Key.Apostrophe, map.Primary(KeyActions.SelectCivilVisible).Key); // "Ä"
        // Where the original's key is taken here, a free one: Num +/- zoom (Einfg/Entf), F tilts (Ende), Komma/Punkt/Ö build (F10-F12).
        Assert.Equal(Key.Insert, map.Primary(KeyActions.SpeedUp).Key);
        Assert.Equal(Key.Delete, map.Primary(KeyActions.SpeedDown).Key);
        Assert.Equal(Key.End, map.Primary(KeyActions.CameraFollow).Key);
        Assert.Equal(Key.F10, map.Primary(KeyActions.SelectVisible).Key);
        Assert.Equal(Key.F11, map.Primary(KeyActions.SelectMilitaryVisible).Key);
        Assert.Equal(Key.F12, map.Primary(KeyActions.SelectAirVisible).Key);
        Assert.Equal(new KeyChord(Key.KpAdd), map.Get(KeyActions.CameraZoomIn, 1)); // the port's zoom keeps Num +
        Assert.Equal(Key.F, map.Primary(KeyActions.CameraTiltDown).Key);

        // Ten control groups: 0 is group 10 (Ctrl+0 stores it, as the original's CreateGroup10).
        Assert.Equal(10, KeyActions.GroupCount);
        Assert.True(map.MatchesKey(KeyActions.Group(10), Key.Key0));
        Assert.False(map.MatchesKey(KeyActions.Group(1), Key.Key0));

        // No clashes: "-" selects ground units in the game and slows a replay down (never at the same time).
        Assert.Empty(map.AllConflicts());
        Assert.Empty(map.FindConflicts(KeyActions.SelectGroundVisible, new KeyChord(Key.Slash)));
        foreach (var id in new[] { KeyActions.Pause, KeyActions.SpeedUp, KeyActions.SpeedDown, KeyActions.SpeedDefault, KeyActions.CameraFollow,
                     KeyActions.CameraToSelection, KeyActions.SelectVisible, KeyActions.SelectMilitaryVisible, KeyActions.SelectGroundVisible,
                     KeyActions.SelectAirVisible, KeyActions.SelectCivilVisible })
        {
            var def = map.Def(id);
            Assert.NotNull(def.Lan); // the install's name of the same shortcut
            Assert.False(string.IsNullOrWhiteSpace(def.Hint), id); // shown in the tooltip
        }

        // Shift+key adds to the selection (the binding has no Shift, so it still matches).
        Assert.True(map.Matches(KeyActions.SelectVisible, Key.F10, KeyMods.Shift));
    }

    [Fact]
    public void Speed_steps_like_the_original()
    {
        var speed = new GameSpeed();
        Assert.Equal(20, speed.Rate);
        Assert.Equal(100, speed.Percent);
        Assert.Equal(1.0, speed.TimeScale);

        // +5 per press up to 50 (250 %), then nothing.
        var rates = new List<int>();
        while (speed.Faster())
            rates.Add(speed.Rate);
        Assert.Equal([25, 30, 35, 40, 45, 50], rates);
        Assert.False(speed.Faster());
        Assert.Equal(2.5, speed.TimeScale);

        // Back to 20, then -5 per press down to 5 (25 %).
        Assert.True(speed.Reset());
        Assert.False(speed.Reset());
        rates.Clear();
        while (speed.Slower())
            rates.Add(speed.Rate);
        Assert.Equal([15, 10, 5], rates);
        Assert.Equal(0.25, speed.TimeScale);
        Assert.Equal(25, speed.Percent);

        // Settings values snap to the grid and the range.
        Assert.Equal(5, GameSpeed.Clamp(0));
        Assert.Equal(50, GameSpeed.Clamp(99));
        Assert.Equal(25, GameSpeed.Clamp(24));
        speed.Rate = 33;
        Assert.Equal(35, speed.Rate);
    }

    [Fact]
    public void Pause_holds_while_any_reason_holds()
    {
        var speed = new GameSpeed { Rate = 30 };
        Assert.True(speed.TogglePlayerPause());
        Assert.True(speed.Paused);
        Assert.Equal(0, speed.TimeScale);
        // The designer opens and closes during the player's pause: still paused.
        Assert.False(speed.SetPause(PauseReason.Designer, true));
        Assert.False(speed.SetPause(PauseReason.Designer, false));
        Assert.True(speed.Paused);
        Assert.False(speed.TogglePlayerPause());
        Assert.Equal(1.5, speed.TimeScale); // the speed is kept through the pause
        // The research window alone pauses too.
        Assert.True(speed.SetPause(PauseReason.Research, true));
        Assert.Equal(0, speed.TimeScale);
        Assert.True(speed.SetPause(PauseReason.Research, false));
        Assert.False(speed.Paused);
    }

    [Fact]
    public void Autosave_rotates_its_slots()
    {
        Assert.Equal("autosave1.e2save", AutosaveSlots.FileName(0, ".e2save"));
        Assert.Equal("autosave3.e2save", AutosaveSlots.FileName(2, ".e2save"));

        // Empty slots first, in order.
        Assert.Equal(0, AutosaveSlots.Next([null, null, null]));
        var t0 = new DateTime(2026, 10, 22, 12, 0, 0, DateTimeKind.Utc);
        Assert.Equal(1, AutosaveSlots.Next([t0, null, null]));
        Assert.Equal(2, AutosaveSlots.Next([t0, t0.AddMinutes(5), null]));
        Assert.Equal(1, AutosaveSlots.Next([t0, null, t0.AddMinutes(5)]));
        // All written: the oldest is replaced, so the sequence goes round.
        DateTime?[] slots = [null, null, null];
        var written = new List<int>();
        for (var i = 0; i < 7; i++)
        {
            var slot = AutosaveSlots.Next(slots);
            written.Add(slot);
            slots[slot] = t0.AddMinutes(5 * i);
        }

        Assert.Equal([0, 1, 2, 0, 1, 2, 0], written);
        Assert.Equal(0, AutosaveSlots.Next([]));

        // Due after the interval of playing time; 0 means off.
        Assert.False(AutosaveSlots.IsDue(299, 300));
        Assert.True(AutosaveSlots.IsDue(300, 300));
        Assert.False(AutosaveSlots.IsDue(10_000, 0));
    }

    [Fact]
    public void Music_follows_the_clock_and_hits()
    {
        // Day from 06:00 (phase 64) to phase 202 (18:56-19:01), night otherwise.
        Assert.False(MusicRules.IsDay(5.99f));
        Assert.True(MusicRules.IsDay(6f));
        Assert.True(MusicRules.IsDay(12f));
        Assert.True(MusicRules.IsDay(18.95f));
        Assert.False(MusicRules.IsDay(19.05f));
        Assert.False(MusicRules.IsDay(23.5f));
        Assert.False(MusicRules.IsDay(0f));
        Assert.Equal(64, MusicRules.Phase(6f));

        Assert.Equal(MusicMood.Day, MusicRules.Choose(10f, null));
        Assert.Equal(MusicMood.Night, MusicRules.Choose(22f, null));
        // A track ending within 20 s of the last hit is followed by war, later by day or night again.
        Assert.Equal(MusicMood.War, MusicRules.Choose(10f, 3));
        Assert.Equal(MusicMood.War, MusicRules.Choose(22f, 19.9));
        Assert.Equal(MusicMood.Night, MusicRules.Choose(22f, 20));

        // The check every 60 ticks: a hit cuts a day or night track short, war plays on.
        Assert.Equal(MusicMood.War, MusicRules.Interrupt(true, MusicMood.Day));
        Assert.Equal(MusicMood.War, MusicRules.Interrupt(true, MusicMood.Night));
        Assert.Null(MusicRules.Interrupt(true, MusicMood.War));
        Assert.Null(MusicRules.Interrupt(false, MusicMood.Day));
        Assert.Equal(60, MusicRules.CheckTicks);
    }

    [Fact]
    public void Music_pack_reads_the_rules_layout()
    {
        // The layout of MUSIC_PACK_ED (made-up names): generic theme, faction theme, statistics, one more, day ×5, night ×5, war ×5.
        string[] ed = ["Main", "MainX", "XStat", "Xnight_2", "Xday_1", "Xday_2", "Xamb", "Xamb", "Xamb", "Xnight_1", "Xnight_2", "Xamb", "Xamb", "Xamb", "Xwar_1", "Xwar_2", "Xwar_3", "", ""];
        var pack = MusicPack.FromFields(ed)!;
        Assert.Equal("MainX", pack.Menu);
        Assert.Equal("XStat", pack.Statistics);
        Assert.Equal(["Xday_1", "Xday_2", "Xamb", "Xamb", "Xamb"], pack.Day);
        Assert.Equal(["Xnight_1", "Xnight_2", "Xamb", "Xamb", "Xamb"], pack.Night);
        Assert.Equal(["Xwar_1", "Xwar_2", "Xwar_3"], pack.War); // the empty slots are left out
        Assert.Equal(pack.Day, pack.Playlist(MusicMood.Day));
        Assert.Empty(pack.Playlist(MusicMood.Statistics));

        // Read without the leading generic theme, the same lists come out.
        var trimmed = MusicPack.FromFields(ed[1..])!;
        Assert.Equal(pack.Day, trimmed.Day);
        Assert.Equal(pack.Night, trimmed.Night);
        Assert.Equal(pack.War, trimmed.War);
        Assert.Null(MusicPack.FromFields(["a", "b"]));
    }
}
